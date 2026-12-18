"""
Diálogos dedicados do Calendário:
- ScheduleDetailDialog: visualização e gestão de agendamentos da tabela `schedules`
- DayEventsDialog: visualização completa de todos os registros de uma data (quando há muitos itens)
Ambos adaptados integralmente aos temas Claro, Escuro e Personalizados (com `refresh_theme`).
"""

import os
import tkinter as tk
from typing import Any, Callable, List, Optional
import customtkinter as ctk

import config
from models.schedule import Schedule
from services.calendar_service import CalendarEvent
from services.schedule_service import ScheduleService
from utils.date_utils import format_date_br, format_date_long_br, parse_date_input
from utils.input_masks import (
    DATE_MASK_PLACEHOLDER,
    TIME_MASK_PLACEHOLDER,
    attach_date_mask,
    attach_time_mask,
    validate_br_date_strict,
    validate_hm_time_strict,
)
from utils.theme_manager import (
    apply_global_fonts_to_tree,
    apply_theme_to_textbox,
    build_calendar_palette,
    contrast_text_color,
    get_ui_font,
)
from utils.window_utils import center_modal_on_parent
from views.components.dialogs import ask_confirmation, show_message


_SCHEDULE_PRIORITY_MAP = {
    "Baixa": "baixa",
    "Normal": "normal",
    "Alta": "alta",
    "Urgente": "urgente",
}
_SCHEDULE_PRIORITY_INV = {v: k for k, v in _SCHEDULE_PRIORITY_MAP.items()}

_SCHEDULE_REPEAT_MAP = {
    "Sem repetição": "none",
    "Diário": "daily",
    "Semanal": "weekly",
    "Mensal": "monthly",
}
_SCHEDULE_REPEAT_INV = {v: k for k, v in _SCHEDULE_REPEAT_MAP.items()}


class ScheduleDetailDialog(ctk.CTkToplevel):
    """
    Janela de detalhes e edição para um agendamento da tabela `schedules`.
    Permite visualizar os detalhes, concluir/reabrir, editar ou excluir o agendamento,
    notificando o calendário imediatamente para atualização automática.
    """

    def __init__(
        self,
        parent,
        schedule_service: ScheduleService,
        user_id: int,
        schedule_id: int,
        on_schedule_changed: Optional[Callable[[], None]] = None,
    ):
        super().__init__(parent.winfo_toplevel())
        self.schedule_service = schedule_service
        self.user_id = user_id
        self.schedule_id = schedule_id
        self.on_schedule_changed = on_schedule_changed
        self.schedule: Optional[Schedule] = None
        self._is_editing = False

        self.title(f"Detalhes do Agendamento #{schedule_id}")
        self.geometry("620x520")
        self.minsize(520, 440)
        self.transient(parent.winfo_toplevel())

        self._icon_photo = None
        self._apply_icon()
        self.after(200, self._apply_icon)

        center_modal_on_parent(self, parent.winfo_toplevel(), 620, 520)
        self.protocol("WM_DELETE_WINDOW", self.destroy)
        self.bind("<Escape>", lambda _e: self.destroy())

        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=0)
        self.grid_rowconfigure(1, weight=1)

        self.top_bar = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.top_bar.grid(row=0, column=0, sticky="ew", padx=16, pady=(14, 8))

        self.lbl_header = ctk.CTkLabel(
            self.top_bar,
            text=f"⏰ Agendamento #{schedule_id}",
            font=get_ui_font(size_delta=3, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_header.pack(side="left", padx=14, pady=10, fill="x", expand=True)

        self.btn_close = ctk.CTkButton(
            self.top_bar,
            text="Fechar",
            width=86,
            height=30,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        )
        self.btn_close.pack(side="right", padx=12, pady=8)

        self.body = ctk.CTkScrollableFrame(self, fg_color="transparent", corner_radius=0)
        self.body.grid(row=1, column=0, sticky="nsew", padx=14, pady=(0, 14))

        self.configure(fg_color=config.COLORS["bg_dark"])
        self.reload()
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

    def _notify_changed(self):
        if self.on_schedule_changed is not None:
            try:
                self.on_schedule_changed()
            except Exception:
                pass

    def reload(self):
        if not self.winfo_exists():
            return
        self.schedule = self.schedule_service.get_schedule_by_id(self.schedule_id, self.user_id)
        for child in self.body.winfo_children():
            child.destroy()

        pal = build_calendar_palette()
        self.configure(fg_color=config.COLORS["bg_dark"])
        self.top_bar.configure(
            fg_color=config.COLORS["card_dark"],
            border_color=config.COLORS["border_dark"],
        )
        self.lbl_header.configure(text_color=config.COLORS["text_dark"])
        self.btn_close.configure(
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["button_text"],
        )

        if self.schedule is None:
            ctk.CTkLabel(
                self.body,
                text="Este agendamento não foi encontrado ou já foi excluído.",
                font=get_ui_font(size_delta=1, weight="bold"),
                text_color=config.COLORS["text_muted"],
            ).pack(pady=40)
            return

        sched = self.schedule
        self.title(f"Agendamento — {sched.title}")
        self.lbl_header.configure(text=f"⏰ Agendamento #{sched.id}")

        if self._is_editing:
            self._render_edit_form(sched, pal)
        else:
            self._render_details(sched, pal)

        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass

    def _render_details(self, sched: Schedule, pal: dict):
        card = ctk.CTkFrame(
            self.body,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        card.pack(fill="x", padx=4, pady=(2, 10))

        # Badges superiores
        badges = ctk.CTkFrame(card, fg_color="transparent")
        badges.pack(fill="x", padx=14, pady=(12, 6))

        ctk.CTkLabel(
            badges,
            text="⏰ Agendamento",
            font=get_ui_font(size_delta=-2, weight="bold"),
            fg_color=pal["schedule_accent"],
            text_color=pal["schedule_badge_fg"],
            corner_radius=6,
            padx=8,
            pady=2,
        ).pack(side="left", padx=(0, 6))

        ctk.CTkLabel(
            badges,
            text=sched.status_label,
            font=get_ui_font(size_delta=-2, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["button_text"],
            corner_radius=6,
            padx=8,
            pady=2,
        ).pack(side="left", padx=(0, 6))

        ctk.CTkLabel(
            badges,
            text=sched.priority_label,
            font=get_ui_font(size_delta=-2, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["button_text"],
            corner_radius=6,
            padx=8,
            pady=2,
        ).pack(side="left")

        ctk.CTkLabel(
            card,
            text=sched.title,
            font=get_ui_font(size_delta=3, weight="bold"),
            text_color=config.COLORS["text_dark"],
            wraplength=540,
            justify="left",
            anchor="w",
        ).pack(fill="x", padx=14, pady=(4, 8))

        # Metadados
        meta = ctk.CTkFrame(
            card,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        meta.pack(fill="x", padx=14, pady=(0, 10))
        meta_txt = (
            f"📅 Data: {sched.date_br} ({format_date_long_br(sched.schedule_date)})\n"
            f"🕒 Horário: {sched.schedule_time or '—'}   |   Repetição: {sched.repeat_label}"
        )
        ctk.CTkLabel(
            meta,
            text=meta_txt,
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["button_text"],
            justify="left",
            anchor="w",
        ).pack(fill="x", padx=12, pady=8)

        # Conteúdo / Observações
        ctk.CTkLabel(
            card,
            text="Descrição / Observações:",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        ).pack(fill="x", padx=14, pady=(0, 4))

        txt = ctk.CTkTextbox(
            card,
            height=130,
            corner_radius=8,
            border_width=1,
            border_color=config.COLORS["border_dark"],
            fg_color=config.COLORS["bg_dark"],
            text_color=config.COLORS["text_dark"],
            wrap="word",
        )
        txt.pack(fill="x", padx=14, pady=(0, 14))
        txt.insert("1.0", sched.content or "Sem observações adicionais.")
        txt.configure(state="disabled")
        apply_theme_to_textbox(txt)

        # Ações
        actions = ctk.CTkFrame(
            self.body,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        actions.pack(fill="x", padx=4, pady=(0, 6))

        act_row = ctk.CTkFrame(actions, fg_color="transparent")
        act_row.pack(fill="x", padx=14, pady=12)

        if sched.status != "concluido":
            ctk.CTkButton(
                act_row,
                text="✅ Concluir",
                width=116,
                height=34,
                corner_radius=8,
                font=get_ui_font(size_delta=-1, weight="bold"),
                fg_color=config.COLORS["success"],
                hover_color=config.COLORS["success_hover"],
                text_color="#FFFFFF",
                command=self._handle_complete,
            ).pack(side="left", padx=(0, 8))
        else:
            ctk.CTkButton(
                act_row,
                text="🔄 Reabrir",
                width=116,
                height=34,
                corner_radius=8,
                font=get_ui_font(size_delta=-1, weight="bold"),
                fg_color=config.COLORS["primary"],
                hover_color=config.COLORS["primary_hover"],
                text_color=pal["today_btn_fg"],
                command=self._handle_reopen,
            ).pack(side="left", padx=(0, 8))

        ctk.CTkButton(
            act_row,
            text="✏️ Editar",
            width=102,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._enter_edit,
        ).pack(side="left", padx=(0, 8))

        ctk.CTkButton(
            act_row,
            text="🗑️ Excluir",
            width=102,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self._handle_delete,
        ).pack(side="right")

    def _render_edit_form(self, sched: Schedule, pal: dict):
        card = ctk.CTkFrame(
            self.body,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        card.pack(fill="x", padx=4, pady=(2, 10))

        ctk.CTkLabel(
            card,
            text="Título *",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=14, pady=(12, 3))

        self.entry_title = ctk.CTkEntry(
            card,
            height=34,
            corner_radius=8,
            fg_color=config.COLORS["bg_dark"],
            text_color=config.COLORS["text_dark"],
            border_color=config.COLORS["border_dark"],
        )
        self.entry_title.pack(fill="x", padx=14, pady=(0, 10))
        self.entry_title.insert(0, sched.title)

        row_dt = ctk.CTkFrame(card, fg_color="transparent")
        row_dt.pack(fill="x", padx=14, pady=(0, 10))
        row_dt.grid_columnconfigure(0, weight=1)
        row_dt.grid_columnconfigure(1, weight=1)

        col_d = ctk.CTkFrame(row_dt, fg_color="transparent")
        col_d.grid(row=0, column=0, sticky="ew", padx=(0, 6))
        ctk.CTkLabel(
            col_d,
            text="Data *",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.entry_date = ctk.CTkEntry(
            col_d,
            height=34,
            corner_radius=8,
            placeholder_text=DATE_MASK_PLACEHOLDER,
            fg_color=config.COLORS["bg_dark"],
            text_color=config.COLORS["text_dark"],
            border_color=config.COLORS["border_dark"],
        )
        self.entry_date.pack(fill="x")
        attach_date_mask(self.entry_date, allow_empty=False)
        self.entry_date.insert(0, sched.date_br)

        col_t = ctk.CTkFrame(row_dt, fg_color="transparent")
        col_t.grid(row=0, column=1, sticky="ew", padx=(6, 0))
        ctk.CTkLabel(
            col_t,
            text="Horário *",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.entry_time = ctk.CTkEntry(
            col_t,
            height=34,
            corner_radius=8,
            placeholder_text=TIME_MASK_PLACEHOLDER,
            fg_color=config.COLORS["bg_dark"],
            text_color=config.COLORS["text_dark"],
            border_color=config.COLORS["border_dark"],
        )
        self.entry_time.pack(fill="x")
        attach_time_mask(self.entry_time, allow_empty=False)
        self.entry_time.insert(0, sched.schedule_time or "09:00")

        row_opt = ctk.CTkFrame(card, fg_color="transparent")
        row_opt.pack(fill="x", padx=14, pady=(0, 10))
        row_opt.grid_columnconfigure(0, weight=1)
        row_opt.grid_columnconfigure(1, weight=1)

        col_p = ctk.CTkFrame(row_opt, fg_color="transparent")
        col_p.grid(row=0, column=0, sticky="ew", padx=(0, 6))
        ctk.CTkLabel(
            col_p,
            text="Prioridade",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.opt_priority = ctk.CTkOptionMenu(
            col_p,
            values=list(_SCHEDULE_PRIORITY_MAP.keys()),
            height=34,
            corner_radius=8,
        )
        self.opt_priority.set(_SCHEDULE_PRIORITY_INV.get(sched.priority, "Normal"))
        self.opt_priority.pack(fill="x")

        col_r = ctk.CTkFrame(row_opt, fg_color="transparent")
        col_r.grid(row=0, column=1, sticky="ew", padx=(6, 0))
        ctk.CTkLabel(
            col_r,
            text="Repetição",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.opt_repeat = ctk.CTkOptionMenu(
            col_r,
            values=list(_SCHEDULE_REPEAT_MAP.keys()),
            height=34,
            corner_radius=8,
        )
        self.opt_repeat.set(_SCHEDULE_REPEAT_INV.get(sched.repeat_interval, "Sem repetição"))
        self.opt_repeat.pack(fill="x")

        ctk.CTkLabel(
            card,
            text="Observações",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=14, pady=(0, 3))
        self.txt_edit_content = ctk.CTkTextbox(
            card,
            height=110,
            corner_radius=8,
            border_width=1,
            border_color=config.COLORS["border_dark"],
            fg_color=config.COLORS["bg_dark"],
            text_color=config.COLORS["text_dark"],
            wrap="word",
        )
        self.txt_edit_content.pack(fill="x", padx=14, pady=(0, 12))
        self.txt_edit_content.insert("1.0", sched.content or "")
        apply_theme_to_textbox(self.txt_edit_content)

        btns = ctk.CTkFrame(card, fg_color="transparent")
        btns.pack(fill="x", padx=14, pady=(0, 14))
        ctk.CTkButton(
            btns,
            text="💾 Salvar Alterações",
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color=pal["today_btn_fg"],
            command=self._handle_save_edit,
        ).pack(side="right", padx=(8, 0))
        ctk.CTkButton(
            btns,
            text="Cancelar",
            height=34,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self._cancel_edit,
        ).pack(side="right")

    def _enter_edit(self):
        self._is_editing = True
        self.reload()

    def _cancel_edit(self):
        self._is_editing = False
        self.reload()

    def _handle_save_edit(self):
        title = self.entry_title.get().strip()
        if not title:
            show_message(self, "Validação", "Informe o título do agendamento.", kind="warning")
            return
        ok_d, date_iso, err_d = validate_br_date_strict(self.entry_date.get(), allow_empty=False)
        if not ok_d or not date_iso:
            show_message(self, "Data Inválida", err_d or "Informe uma data válida (DD/MM/AAAA).", kind="warning")
            return
        ok_t, hhmm, err_t = validate_hm_time_strict(self.entry_time.get(), allow_empty=False)
        if not ok_t or not hhmm:
            show_message(self, "Horário Inválido", err_t or "Informe um horário válido (HH:MM).", kind="warning")
            return

        prio = _SCHEDULE_PRIORITY_MAP.get(self.opt_priority.get(), "normal")
        rep = _SCHEDULE_REPEAT_MAP.get(self.opt_repeat.get(), "none")
        content = self.txt_edit_content.get("1.0", "end-1c").strip()

        ok, msg = self.schedule_service.update_schedule(
            schedule_id=self.schedule_id,
            user_id=self.user_id,
            title=title,
            content=content,
            schedule_date=date_iso,
            schedule_time=hhmm,
            priority=prio,
            repeat_interval=rep,
        )
        if not ok:
            show_message(self, "Erro", msg, kind="danger")
            return
        self._is_editing = False
        self.reload()
        self._notify_changed()

    def _handle_complete(self):
        ok, msg = self.schedule_service.set_status(self.schedule_id, self.user_id, "concluido")
        if ok:
            self.reload()
            self._notify_changed()
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_reopen(self):
        ok, msg = self.schedule_service.set_status(self.schedule_id, self.user_id, "pendente")
        if ok:
            self.reload()
            self._notify_changed()
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_delete(self):
        if self.schedule is None:
            return
        if not ask_confirmation(
            self,
            "Excluir Agendamento",
            f"Deseja excluir permanentemente o agendamento '{self.schedule.title}'?",
            kind="danger",
        ):
            return
        ok, msg = self.schedule_service.delete_schedule(self.schedule_id, self.user_id)
        if ok:
            self._notify_changed()
            self.destroy()
        else:
            show_message(self, "Erro", msg, kind="danger")

    def refresh_theme(self):
        if self.winfo_exists():
            self.reload()


class DayEventsDialog(ctk.CTkToplevel):
    """
    Janela rolável que exibe TODOS os registros (Notas, Agendamentos e Tarefas)
    de uma data específica quando há muitos itens no mesmo dia.
    """

    def __init__(
        self,
        parent,
        date_iso: str,
        events_loader: Callable[[str], List[CalendarEvent]],
        on_open_event: Callable[[CalendarEvent], None],
        on_new_task: Optional[Callable[[str], None]] = None,
        on_open_note: Optional[Callable[[str], None]] = None,
    ):
        super().__init__(parent.winfo_toplevel())
        self.date_iso = date_iso
        self.events_loader = events_loader
        self.on_open_event = on_open_event
        self.on_new_task = on_new_task
        self.on_open_note = on_open_note
        self.events: List[CalendarEvent] = []

        self.title(f"Registros de {format_date_br(date_iso)}")
        self.geometry("680x560")
        self.minsize(540, 420)
        self.transient(parent.winfo_toplevel())

        self._icon_photo = None
        self._apply_icon()
        self.after(200, self._apply_icon)

        center_modal_on_parent(self, parent.winfo_toplevel(), 680, 560)
        self.protocol("WM_DELETE_WINDOW", self.destroy)
        self.bind("<Escape>", lambda _e: self.destroy())

        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=0)
        self.grid_rowconfigure(1, weight=1)

        self.top_bar = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.top_bar.grid(row=0, column=0, sticky="ew", padx=16, pady=(14, 8))

        title_col = ctk.CTkFrame(self.top_bar, fg_color="transparent")
        title_col.pack(side="left", padx=14, pady=10, fill="x", expand=True)

        self.lbl_title = ctk.CTkLabel(
            title_col,
            text=f"📅 {format_date_long_br(date_iso)}",
            font=get_ui_font(size_delta=3, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_title.pack(fill="x", anchor="w")

        self.lbl_sub = ctk.CTkLabel(
            title_col,
            text="",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        self.lbl_sub.pack(fill="x", anchor="w")

        self.btn_close = ctk.CTkButton(
            self.top_bar,
            text="Fechar",
            width=84,
            height=30,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        )
        self.btn_close.pack(side="right", padx=12, pady=10)

        self.scroll = ctk.CTkScrollableFrame(self, fg_color="transparent", corner_radius=0)
        self.scroll.grid(row=1, column=0, sticky="nsew", padx=14, pady=(0, 14))

        self.reload()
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

    def reload(self):
        if not self.winfo_exists():
            return
        pal = build_calendar_palette()
        self.configure(fg_color=config.COLORS["bg_dark"])
        self.top_bar.configure(
            fg_color=config.COLORS["card_dark"],
            border_color=config.COLORS["border_dark"],
        )
        self.lbl_title.configure(text_color=config.COLORS["text_dark"])
        self.lbl_sub.configure(text_color=config.COLORS["text_muted"])
        self.btn_close.configure(
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["button_text"],
        )

        for child in self.scroll.winfo_children():
            child.destroy()

        self.events = list(self.events_loader(self.date_iso) or [])
        n_notes = sum(1 for e in self.events if e.event_type == "note")
        n_sched = sum(1 for e in self.events if e.event_type == "schedule")
        n_tasks = sum(1 for e in self.events if e.event_type == "task")
        self.lbl_sub.configure(
            text=f"{len(self.events)} registros • 📝 {n_notes} nota(s) • ⏰ {n_sched} agendamento(s) • ✅ {n_tasks} tarefa(s)"
        )

        if not self.events:
            ctk.CTkLabel(
                self.scroll,
                text="Nenhum registro encontrado para esta data.",
                font=get_ui_font(size_delta=0),
                text_color=config.COLORS["text_muted"],
            ).pack(pady=40)
            return

        for ev in self.events:
            if ev.event_type == "note":
                acc, badge_fg = pal["note_accent"], pal["note_badge_fg"]
            elif ev.is_overdue and not ev.is_completed and not ev.is_canceled:
                acc, badge_fg = pal["overdue_accent"], pal["overdue_badge_fg"]
            elif ev.event_type == "schedule":
                acc, badge_fg = pal["schedule_accent"], pal["schedule_badge_fg"]
            else:
                acc, badge_fg = pal["task_accent"], pal["task_badge_fg"]

            card = ctk.CTkFrame(
                self.scroll,
                corner_radius=10,
                fg_color=config.COLORS["card_dark"],
                border_width=1,
                border_color=acc,
                cursor="hand2",
            )
            card.pack(fill="x", padx=4, pady=4)

            row_top = ctk.CTkFrame(card, fg_color="transparent")
            row_top.pack(fill="x", padx=12, pady=(8, 3))

            ctk.CTkLabel(
                row_top,
                text=f"{ev.icon} {ev.type_label}",
                font=get_ui_font(size_delta=-2, weight="bold"),
                fg_color=acc,
                text_color=badge_fg,
                corner_radius=6,
                padx=8,
                pady=2,
            ).pack(side="left", padx=(0, 6))

            if ev.time_str:
                ctk.CTkLabel(
                    row_top,
                    text=f"🕒 {ev.time_str}",
                    font=get_ui_font(size_delta=-2, weight="bold"),
                    fg_color=config.COLORS["card_dark_alt"],
                    text_color=config.COLORS["button_text"],
                    corner_radius=6,
                    padx=7,
                    pady=2,
                ).pack(side="left", padx=(0, 6))

            if ev.status_label:
                ctk.CTkLabel(
                    row_top,
                    text=ev.status_label,
                    font=get_ui_font(size_delta=-2),
                    text_color=config.COLORS["text_muted"],
                ).pack(side="left", padx=(0, 6))

            ctk.CTkButton(
                row_top,
                text="Abrir",
                width=74,
                height=26,
                corner_radius=6,
                font=get_ui_font(size_delta=-2, weight="bold"),
                fg_color=acc,
                hover_color=config.COLORS["primary_hover"],
                text_color=badge_fg,
                command=lambda item=ev: self.on_open_event(item),
            ).pack(side="right")

            lbl_t = ctk.CTkLabel(
                card,
                text=ev.title,
                font=get_ui_font(size_delta=0, weight="bold"),
                text_color=config.COLORS["text_dark"],
                wraplength=580,
                justify="left",
                anchor="w",
            )
            lbl_t.pack(fill="x", padx=12, pady=(2, 2))

            if ev.subtitle:
                lbl_s = ctk.CTkLabel(
                    card,
                    text=ev.subtitle,
                    font=get_ui_font(size_delta=-1),
                    text_color=config.COLORS["text_muted"],
                    wraplength=580,
                    justify="left",
                    anchor="w",
                )
                lbl_s.pack(fill="x", padx=12, pady=(0, 8))
            else:
                lbl_t.pack_configure(pady=(2, 8))

            for click_w in (card, lbl_t):
                click_w.bind("<Button-1>", lambda _e, item=ev: self.on_open_event(item))

        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass

    def refresh_theme(self):
        if self.winfo_exists():
            self.reload()
