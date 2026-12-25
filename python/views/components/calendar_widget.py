import calendar
import datetime
import re
import tkinter as tk
from typing import Any, Callable, Dict, List, Optional, Set, Tuple
import customtkinter as ctk

import config
from utils.date_utils import MESES_PT, get_today_iso
from utils.input_masks import DATE_MASK_PLACEHOLDER, attach_date_mask
from utils.theme_manager import (
    build_calendar_palette,
    get_active_visual_settings,
    get_ui_font,
)


def _select_representative_events(events: List[Any], limit: int) -> List[Any]:
    """
    Seleciona até `limit` eventos para exibição direta na célula do dia,
    priorizando mostrar pelo menos um representante de cada tipo presente
    (Agendamento, Tarefa e Nota) quando o dia possui muitos registros.
    """
    if len(events) <= limit:
        return list(events)
    if limit <= 0:
        return []

    chosen: List[Any] = []
    chosen_ids: Set[int] = set()

    # 1ª passada: tenta incluir 1 item de cada tipo presente
    for ev_type in ("schedule", "task", "note"):
        if len(chosen) >= limit:
            break
        for idx, ev in enumerate(events):
            if idx not in chosen_ids and getattr(ev, "event_type", "") == ev_type:
                chosen.append(ev)
                chosen_ids.add(idx)
                break

    # 2ª passada: completa os espaços restantes na ordem original
    for idx, ev in enumerate(events):
        if len(chosen) >= limit:
            break
        if idx not in chosen_ids:
            chosen.append(ev)
            chosen_ids.add(idx)

    return chosen


class _DayCellFrame(tk.Frame):
    """
    Célula de dia ultraleve baseada em `tk.Frame` (sem overhead de Canvas CustomTkinter),
    com interface compatível com `fg_color`/`border_color`/`border_width` para temas e hover.
    """

    def __init__(
        self,
        master,
        fg_color: str = "#FFFFFF",
        border_width: int = 1,
        border_color: str = "#CBD5E1",
        **kwargs,
    ):
        self._fg_color = fg_color
        self._border_color = border_color
        self._border_width = int(border_width)
        super().__init__(
            master,
            bg=fg_color,
            bd=0,
            highlightthickness=self._border_width,
            highlightbackground=border_color,
            highlightcolor=border_color,
            **kwargs,
        )

    def configure(self, cnf=None, **kw):
        if "fg_color" in kw:
            self._fg_color = kw.pop("fg_color")
            kw["bg"] = self._fg_color
        if "border_color" in kw:
            self._border_color = kw.pop("border_color")
            kw["highlightbackground"] = self._border_color
            kw["highlightcolor"] = self._border_color
        if "border_width" in kw:
            self._border_width = int(kw.pop("border_width"))
            kw["highlightthickness"] = self._border_width
        return super().configure(cnf, **kw)

    config = configure

    def cget(self, key: str):
        if key == "fg_color":
            return self._fg_color
        if key == "border_color":
            return self._border_color
        if key == "border_width":
            return self._border_width
        return super().cget(key)


class CalendarWidget(ctk.CTkFrame):
    """
    Componente moderno de calendário mensal para CustomTkinter.
    - Exibe dias do mês com destaque claro para o dia atual e o dia selecionado
    - Exibe notas, agendamentos e tarefas diferenciados visualmente dentro de cada dia
    - Trata dias com muitos registros exibindo indicador clicável '+N mais' sem quebrar o layout
    - Permite clicar diretamente em notas, agendamentos, tarefas ou datas
    - Adapta 100% das cores, textos, bordas, botões e hover aos temas Claro, Escuro e Personalizados
    - Permite clicar no cabeçalho mês/ano para digitar e pular para qualquer data diretamente
    """

    def __init__(
        self,
        master,
        on_date_selected: Optional[Callable[[str], None]] = None,
        on_month_changed: Optional[Callable[[int, int], None]] = None,
        on_event_clicked: Optional[Callable[[Any], None]] = None,
        on_more_clicked: Optional[Callable[[str], None]] = None,
        selected_date_iso: Optional[str] = None,
        max_visible_events: int = 3,
        show_legend: bool = True,
        defer_render: bool = False,
        **kwargs,
    ):
        self._palette: Dict[str, str] = build_calendar_palette()
        kwargs.setdefault("corner_radius", 12)
        kwargs.setdefault("fg_color", self._palette["calendar_bg"])
        kwargs.setdefault("border_width", 1)
        kwargs.setdefault("border_color", self._palette["calendar_border"])
        super().__init__(master, **kwargs)

        self.on_date_selected = on_date_selected
        self.on_month_changed = on_month_changed
        self.on_event_clicked = on_event_clicked
        self.on_more_clicked = on_more_clicked
        self.max_visible_events = max(1, int(max_visible_events))
        self.show_legend = bool(show_legend)

        today = datetime.date.today()
        self.current_year = today.year
        self.current_month = today.month

        self.selected_date = selected_date_iso or today.isoformat()
        if self.selected_date:
            try:
                dt = datetime.date.fromisoformat(self.selected_date)
                self.current_year = dt.year
                self.current_month = dt.month
            except Exception:
                pass

        self.dates_with_notes: Set[str] = set()
        self.events_by_date: Dict[str, List[Any]] = {}
        self.day_buttons: List[Any] = []
        self.day_cells: Dict[str, Dict[str, Any]] = {}
        self.weekday_labels: List[ctk.CTkLabel] = []
        self._legend_items: List[Tuple[tk.Frame, tk.Label, str]] = []

        self._build_ui()
        if not defer_render:
            self._render_calendar()

    # ==========================================================================
    # CONSTRUÇÃO DA INTERFACE E APLICAÇÃO DE TEMA
    # ==========================================================================

    def _get_font_family(self) -> str:
        cfg = get_active_visual_settings()
        return str(cfg.get("fonte_geral") or "Segoe UI")

    def _build_ui(self):
        pal = self._palette

        # Container do cabeçalho (navegação de mês/ano)
        self.header_frame = ctk.CTkFrame(self, fg_color="transparent")
        self.header_frame.pack(fill="x", padx=12, pady=(10, 6))

        # 1. Modo Normal: Botões de navegação e mês/ano clicável
        self.nav_mode_frame = ctk.CTkFrame(self.header_frame, fg_color="transparent")
        self.nav_mode_frame.pack(fill="x")

        self.btn_prev_month = ctk.CTkButton(
            self.nav_mode_frame,
            text="◀",
            width=34,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=0, weight="bold"),
            fg_color=pal["nav_btn_bg"],
            hover_color=pal["nav_btn_hover"],
            text_color=pal["nav_btn_fg"],
            command=self._prev_month,
        )
        self.btn_prev_month.pack(side="left")

        # Botão interativo do mês/ano: ao clicar, abre o campo para digitação direta
        self.btn_month_year = ctk.CTkButton(
            self.nav_mode_frame,
            text="",
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=2, weight="bold"),
            fg_color="transparent",
            hover_color=pal["month_title_hover"],
            text_color=pal["month_title_fg"],
            cursor="hand2",
            command=self._enter_edit_mode,
        )
        self.btn_month_year.pack(side="left", expand=True, fill="x", padx=6)
        self.lbl_month_year = self.btn_month_year  # Compatibilidade

        self.btn_next_month = ctk.CTkButton(
            self.nav_mode_frame,
            text="▶",
            width=34,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=0, weight="bold"),
            fg_color=pal["nav_btn_bg"],
            hover_color=pal["nav_btn_hover"],
            text_color=pal["nav_btn_fg"],
            command=self._next_month,
        )
        self.btn_next_month.pack(side="right")

        # Botão Hoje
        self.btn_today = ctk.CTkButton(
            self.nav_mode_frame,
            text="Hoje",
            width=58,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=pal["today_btn_bg"],
            hover_color=pal["today_btn_hover"],
            text_color=pal["today_btn_fg"],
            command=self._go_today,
        )
        self.btn_today.pack(side="right", padx=(0, 6))

        # 2. Modo Edição: Permite digitar data específica (DD/MM/AAAA, MM/AAAA, etc.)
        self.edit_mode_frame = ctk.CTkFrame(self.header_frame, fg_color="transparent")

        self.entry_date = ctk.CTkEntry(
            self.edit_mode_frame,
            placeholder_text=DATE_MASK_PLACEHOLDER,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1),
            fg_color=pal["entry_bg"],
            text_color=pal["entry_fg"],
            border_width=1,
            border_color=pal["entry_border"],
        )
        self.entry_date.pack(side="left", fill="x", expand=True, padx=(0, 6))
        attach_date_mask(self.entry_date, allow_empty=False)
        self.entry_date.bind("<Return>", lambda event: self._confirm_date_input())
        self.entry_date.bind("<Escape>", lambda event: self._exit_edit_mode())

        self.btn_confirm_date = ctk.CTkButton(
            self.edit_mode_frame,
            text="Ir",
            width=42,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=pal["today_btn_bg"],
            hover_color=pal["today_btn_hover"],
            text_color=pal["today_btn_fg"],
            command=self._confirm_date_input,
        )
        self.btn_confirm_date.pack(side="left", padx=(0, 4))

        self.btn_cancel_date = ctk.CTkButton(
            self.edit_mode_frame,
            text="✕",
            width=34,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=pal["nav_btn_bg"],
            hover_color=config.COLORS["danger"],
            text_color=pal["nav_btn_fg"],
            command=self._exit_edit_mode,
        )
        self.btn_cancel_date.pack(side="left")

        # Cabeçalho dos dias da semana (Segunda a Domingo)
        self.weekdays_frame = ctk.CTkFrame(
            self,
            corner_radius=8,
            fg_color=pal["header_bg"],
            border_width=1,
            border_color=pal["cell_border"],
        )
        self.weekdays_frame.pack(fill="x", padx=10, pady=(2, 4))

        dias_siglas = ["Seg", "Ter", "Qua", "Qui", "Sex", "Sáb", "Dom"]
        self.weekday_labels.clear()
        for col, dia in enumerate(dias_siglas):
            is_weekend = col >= 5
            lbl = ctk.CTkLabel(
                self.weekdays_frame,
                text=dia,
                height=26,
                font=get_ui_font(size_delta=-2, weight="bold"),
                text_color=pal["weekend_header_fg"] if is_weekend else pal["header_text"],
            )
            lbl.grid(row=0, column=col, padx=2, pady=3, sticky="ew")
            self.weekdays_frame.grid_columnconfigure(col, weight=1, uniform="cal_col")
            self.weekday_labels.append(lbl)

        # Grade dos dias do mês
        self.grid_frame = ctk.CTkFrame(self, fg_color="transparent")
        self.grid_frame.pack(fill="both", expand=True, padx=8, pady=(2, 6))
        for col in range(7):
            self.grid_frame.grid_columnconfigure(col, weight=1, uniform="cal_grid_col")

        # Rodapé de legenda visual
        self.legend_frame = ctk.CTkFrame(
            self,
            corner_radius=8,
            fg_color=pal["legend_bg"],
            border_width=1,
            border_color=pal["cell_border"],
        )
        if self.show_legend:
            self.legend_frame.pack(fill="x", padx=10, pady=(2, 10))
            self._build_legend()

    def _build_legend(self):
        for child in self.legend_frame.winfo_children():
            child.destroy()
        self._legend_items.clear()

        pal = self._palette
        fam = self._get_font_family()
        inner = tk.Frame(self.legend_frame, bg=pal["legend_bg"], bd=0, highlightthickness=0)
        inner.pack(fill="x", padx=10, pady=5)
        self._legend_inner = inner

        specs = [
            ("note_accent", "📝 Notas"),
            ("schedule_accent", "⏰ Agendamentos"),
            ("task_accent", "✅ Tarefas"),
            ("today_badge_bg", "📌 Hoje"),
        ]
        for color_key, label_txt in specs:
            item_box = tk.Frame(inner, bg=pal["legend_bg"], bd=0, highlightthickness=0)
            item_box.pack(side="left", padx=(0, 12))

            dot = tk.Frame(item_box, bg=pal[color_key], width=9, height=9, bd=0, highlightthickness=0)
            dot.pack(side="left", padx=(0, 5), pady=2)
            dot.pack_propagate(False)

            lbl = tk.Label(
                item_box,
                text=label_txt,
                bg=pal["legend_bg"],
                fg=pal["legend_fg"],
                font=(fam, 9, "bold"),
            )
            lbl.pack(side="left")
            self._legend_items.append((dot, lbl, color_key))

    def refresh_theme(self):
        """
        Reaplica imediatamente todas as cores, bordas, fontes e destaques do calendário
        a partir das configurações visuais ativas (Claro, Escuro ou Personalizado).
        """
        if not self.winfo_exists():
            return
        self._palette = build_calendar_palette()
        pal = self._palette

        try:
            self.configure(
                fg_color=pal["calendar_bg"],
                border_color=pal["calendar_border"],
            )
            self.btn_prev_month.configure(
                fg_color=pal["nav_btn_bg"],
                hover_color=pal["nav_btn_hover"],
                text_color=pal["nav_btn_fg"],
                font=get_ui_font(size_delta=0, weight="bold"),
            )
            self.btn_next_month.configure(
                fg_color=pal["nav_btn_bg"],
                hover_color=pal["nav_btn_hover"],
                text_color=pal["nav_btn_fg"],
                font=get_ui_font(size_delta=0, weight="bold"),
            )
            self.btn_month_year.configure(
                fg_color="transparent",
                hover_color=pal["month_title_hover"],
                text_color=pal["month_title_fg"],
                font=get_ui_font(size_delta=2, weight="bold"),
            )
            self.btn_today.configure(
                fg_color=pal["today_btn_bg"],
                hover_color=pal["today_btn_hover"],
                text_color=pal["today_btn_fg"],
                font=get_ui_font(size_delta=-1, weight="bold"),
            )
            self.entry_date.configure(
                fg_color=pal["entry_bg"],
                text_color=pal["entry_fg"],
                border_color=pal["entry_border"],
                font=get_ui_font(size_delta=-1),
            )
            self.btn_confirm_date.configure(
                fg_color=pal["today_btn_bg"],
                hover_color=pal["today_btn_hover"],
                text_color=pal["today_btn_fg"],
                font=get_ui_font(size_delta=-1, weight="bold"),
            )
            self.btn_cancel_date.configure(
                fg_color=pal["nav_btn_bg"],
                hover_color=config.COLORS["danger"],
                text_color=pal["nav_btn_fg"],
                font=get_ui_font(size_delta=-1, weight="bold"),
            )
            self.weekdays_frame.configure(
                fg_color=pal["header_bg"],
                border_color=pal["cell_border"],
            )
            for idx, lbl in enumerate(self.weekday_labels):
                lbl.configure(
                    text_color=pal["weekend_header_fg"] if idx >= 5 else pal["header_text"],
                    font=get_ui_font(size_delta=-2, weight="bold"),
                )
            if self.show_legend and self.legend_frame.winfo_exists():
                self.legend_frame.configure(
                    fg_color=pal["legend_bg"],
                    border_color=pal["cell_border"],
                )
                self._build_legend()
        except Exception:
            pass

        self._render_calendar()

    # ==========================================================================
    # RENDERIZAÇÃO DA GRADE MENSAL COM EVENTOS
    # ==========================================================================

    def get_visible_date_range(self) -> Tuple[str, str]:
        """Retorna `(primeiro_dia_visivel_iso, ultimo_dia_visivel_iso)` da grade do mês atual."""
        cal = calendar.Calendar(firstweekday=0)
        weeks = cal.monthdatescalendar(self.current_year, self.current_month)
        return weeks[0][0].isoformat(), weeks[-1][-1].isoformat()

    def _get_day_events(self, day_iso: str) -> List[Any]:
        """Retorna a lista de eventos da data, mantendo compatibilidade com `set_dates_with_notes`."""
        evs = list(self.events_by_date.get(day_iso, []))
        if day_iso in self.dates_with_notes and not any(
            getattr(e, "event_type", "") == "note" for e in evs
        ):
            # Fallback leve quando apenas `set_dates_with_notes` foi chamado
            evs.append(
                type(
                    "_NoteStub",
                    (),
                    {
                        "event_type": "note",
                        "date_iso": day_iso,
                        "title": "Anotação",
                        "source": "diary",
                        "icon": "📝",
                        "time_str": "",
                        "is_overdue": False,
                        "is_completed": False,
                        "is_canceled": False,
                        "chip_text": "📝 Anotação",
                    },
                )()
            )
        return evs

    def _event_colors(self, ev: Any, pal: Dict[str, str]) -> Tuple[str, str, str, str]:
        """Retorna `(accent, bg, hover_bg, fg)` do chip conforme tipo e estado do evento."""
        ev_type = getattr(ev, "event_type", "task")
        is_overdue = bool(getattr(ev, "is_overdue", False))
        is_completed = bool(getattr(ev, "is_completed", False))
        is_canceled = bool(getattr(ev, "is_canceled", False))

        if ev_type == "note":
            return pal["note_accent"], pal["note_bg"], pal["note_hover"], pal["note_fg"]
        if is_completed or is_canceled:
            return pal["done_accent"], pal["done_bg"], pal["done_hover"], pal["done_fg"]
        if is_overdue:
            return pal["overdue_accent"], pal["overdue_bg"], pal["overdue_hover"], pal["overdue_fg"]
        if ev_type == "schedule":
            return pal["schedule_accent"], pal["schedule_bg"], pal["schedule_hover"], pal["schedule_fg"]
        return pal["task_accent"], pal["task_bg"], pal["task_hover"], pal["task_fg"]

    def _render_calendar(self):
        pal = self._palette
        fam = self._get_font_family()

        # Atualiza título do mês e ano com indicador visual de interatividade
        nome_mes = MESES_PT[self.current_month - 1]
        self.btn_month_year.configure(text=f"{nome_mes} {self.current_year}  ▾")

        # Limpa células anteriores
        for widget in self.day_buttons:
            try:
                widget.destroy()
            except Exception:
                pass
        self.day_buttons.clear()
        self.day_cells.clear()

        cal = calendar.Calendar(firstweekday=0)  # 0 = Segunda-feira
        month_days = cal.monthdatescalendar(self.current_year, self.current_month)
        today_iso = get_today_iso()

        # Configura pesos uniformes das linhas
        for r in range(6):
            self.grid_frame.grid_rowconfigure(r, weight=1 if r < len(month_days) else 0, minsize=86 if r < len(month_days) else 0)

        for row_idx, week in enumerate(month_days):
            for col_idx, day_date in enumerate(week):
                day_iso = day_date.isoformat()
                is_current_month = (day_date.month == self.current_month)
                is_selected = (day_iso == self.selected_date)
                is_today = (day_iso == today_iso)
                events = self._get_day_events(day_iso)

                # Define superfície e borda da célula
                if is_selected:
                    base_bg = pal["selected_bg"]
                    hover_bg = pal["selected_hover_bg"]
                    border_width = 2
                    border_color = pal["selected_border"]
                    num_fg = pal["selected_day_fg"]
                elif is_today:
                    base_bg = pal["today_bg"]
                    hover_bg = pal["today_hover_bg"]
                    border_width = 2
                    border_color = pal["today_border"]
                    num_fg = pal["day_number_fg"]
                elif is_current_month:
                    base_bg = pal["cell_bg"]
                    hover_bg = pal["cell_hover_bg"]
                    border_width = 1
                    border_color = pal["cell_border"]
                    num_fg = pal["day_number_fg"]
                else:
                    base_bg = pal["cell_other_month_bg"]
                    hover_bg = pal["cell_hover_bg"]
                    border_width = 1
                    border_color = pal["cell_border"]
                    num_fg = pal["day_other_month_fg"]

                cell = _DayCellFrame(
                    self.grid_frame,
                    fg_color=base_bg,
                    border_width=border_width,
                    border_color=border_color,
                    cursor="hand2",
                )
                cell.grid(row=row_idx, column=col_idx, padx=2, pady=2, sticky="nsew")
                cell.grid_propagate(False)
                cell.pack_propagate(False)

                # Conteúdo interno leve em tk.Frame com fundo sincronizado ao base_bg
                inner = tk.Frame(cell, bg=base_bg, bd=0, highlightthickness=0, cursor="hand2")
                inner.pack(fill="both", expand=True, padx=4, pady=3)

                # Topo da célula: número do dia + selo "Hoje" / pontinhos de tipos
                top_bar = tk.Frame(inner, bg=base_bg, bd=0, highlightthickness=0, cursor="hand2")
                top_bar.pack(fill="x", pady=(0, 2))

                if is_today:
                    lbl_day = tk.Label(
                        top_bar,
                        text=f" {day_date.day} ",
                        bg=pal["today_badge_bg"],
                        fg=pal["today_badge_fg"],
                        font=(fam, 9, "bold"),
                        padx=3,
                        pady=0,
                        cursor="hand2",
                    )
                else:
                    lbl_day = tk.Label(
                        top_bar,
                        text=str(day_date.day),
                        bg=base_bg,
                        fg=num_fg,
                        font=(fam, 9, "bold" if (is_selected or events) else "normal"),
                        padx=2,
                        pady=0,
                        cursor="hand2",
                    )
                lbl_day.pack(side="left")

                # Mini pontos coloridos por tipo presente no dia (leitura instantânea)
                dots_frame = tk.Frame(top_bar, bg=base_bg, bd=0, highlightthickness=0, cursor="hand2")
                dots_frame.pack(side="right", padx=(2, 0))
                present_types = []
                for t_key, c_key in (
                    ("note", "note_accent"),
                    ("schedule", "schedule_accent"),
                    ("task", "task_accent"),
                ):
                    if any(getattr(e, "event_type", "") == t_key for e in events):
                        present_types.append(c_key)
                for c_key in present_types:
                    dot = tk.Frame(
                        dots_frame,
                        bg=pal[c_key],
                        width=6,
                        height=6,
                        bd=0,
                        highlightthickness=0,
                        cursor="hand2",
                    )
                    dot.pack(side="left", padx=1, pady=4)
                    dot.pack_propagate(False)
                    dot.bind("<Button-1>", lambda _e, d=day_iso: self._on_day_clicked(d))

                # Área dos chips de eventos dentro do dia
                events_box = tk.Frame(inner, bg=base_bg, bd=0, highlightthickness=0, cursor="hand2")
                events_box.pack(fill="both", expand=True)

                event_chips: List[Dict[str, Any]] = []
                more_chip_widget = None

                if events:
                    max_slots = self.max_visible_events
                    if len(events) > max_slots:
                        show_count = max(1, max_slots - 1)
                        visible_events = _select_representative_events(events, show_count)
                        hidden_count = len(events) - len(visible_events)
                    else:
                        visible_events = list(events)
                        hidden_count = 0

                    for ev in visible_events:
                        ev_acc, ev_bg, ev_hover, ev_fg = self._event_colors(ev, pal)
                        chip_row = tk.Frame(
                            events_box,
                            bg=ev_bg,
                            bd=0,
                            highlightthickness=0,
                            cursor="hand2",
                        )
                        chip_row.pack(fill="x", pady=1)

                        stripe = tk.Frame(
                            chip_row,
                            bg=ev_acc,
                            width=3,
                            bd=0,
                            highlightthickness=0,
                            cursor="hand2",
                        )
                        stripe.pack(side="left", fill="y")

                        raw_txt = getattr(ev, "chip_text", "") or getattr(ev, "title", "")
                        if len(raw_txt) > 22:
                            display_txt = raw_txt[:20].rstrip() + "…"
                        else:
                            display_txt = raw_txt

                        lbl_chip = tk.Label(
                            chip_row,
                            text=display_txt,
                            bg=ev_bg,
                            fg=ev_fg,
                            font=(fam, 8, "bold" if getattr(ev, "event_type", "") == "schedule" else "normal"),
                            anchor="w",
                            padx=3,
                            pady=0,
                            cursor="hand2",
                        )
                        lbl_chip.pack(side="left", fill="x", expand=True)

                        # Hover e clique individuais do chip
                        def _chip_enter(_e, row_w=chip_row, lbl_w=lbl_chip, h_bg=ev_hover):
                            try:
                                row_w.configure(bg=h_bg)
                                lbl_w.configure(bg=h_bg)
                            except Exception:
                                pass

                        def _chip_leave(_e, row_w=chip_row, lbl_w=lbl_chip, n_bg=ev_bg):
                            try:
                                row_w.configure(bg=n_bg)
                                lbl_w.configure(bg=n_bg)
                            except Exception:
                                pass

                        def _chip_click(_e, d=day_iso, event_obj=ev):
                            self._on_event_chip_clicked(d, event_obj)
                            return "break"

                        for w_part in (chip_row, stripe, lbl_chip):
                            w_part.bind("<Enter>", _chip_enter)
                            w_part.bind("<Leave>", _chip_leave)
                            w_part.bind("<Button-1>", _chip_click)

                        event_chips.append(
                            {
                                "event": ev,
                                "frame": chip_row,
                                "label": lbl_chip,
                                "bg": ev_bg,
                                "fg": ev_fg,
                                "accent": ev_acc,
                            }
                        )

                    if hidden_count > 0:
                        more_lbl = tk.Label(
                            events_box,
                            text=f"+{hidden_count} mais",
                            bg=pal["more_bg"],
                            fg=pal["more_fg"],
                            font=(fam, 8, "bold"),
                            anchor="center",
                            padx=4,
                            pady=0,
                            cursor="hand2",
                        )
                        more_lbl.pack(fill="x", pady=(1, 0))

                        def _more_enter(_e, w=more_lbl, h_bg=pal["more_hover"], h_fg=pal["nav_btn_hover_fg"]):
                            try:
                                w.configure(bg=h_bg, fg=h_fg)
                            except Exception:
                                pass

                        def _more_leave(_e, w=more_lbl, n_bg=pal["more_bg"], n_fg=pal["more_fg"]):
                            try:
                                w.configure(bg=n_bg, fg=n_fg)
                            except Exception:
                                pass

                        def _more_click(_e, d=day_iso):
                            self._on_more_chip_clicked(d)
                            return "break"

                        more_lbl.bind("<Enter>", _more_enter)
                        more_lbl.bind("<Leave>", _more_leave)
                        more_lbl.bind("<Button-1>", _more_click)
                        more_chip_widget = more_lbl

                # Vincula clique e hover da célula do dia
                bg_sync_widgets = [inner, top_bar, dots_frame, events_box]
                if not is_today:
                    bg_sync_widgets.append(lbl_day)

                def _apply_cell_hover(
                    entering: bool,
                    c_frame=cell,
                    sync_list=bg_sync_widgets,
                    n_bg=base_bg,
                    h_bg=hover_bg,
                    n_border=border_color,
                    h_border=pal["cell_hover_border"],
                ):
                    target_bg = h_bg if entering else n_bg
                    target_border = h_border if entering else n_border
                    try:
                        if not c_frame.winfo_exists():
                            return
                        c_frame.configure(fg_color=target_bg, border_color=target_border)
                        for sw in sync_list:
                            if sw.winfo_exists():
                                sw.configure(bg=target_bg)
                    except Exception:
                        pass

                def _on_cell_leave(event=None, c_frame=cell, cb=_apply_cell_hover):
                    try:
                        # Evita piscar quando o mouse move entre filhos internos da mesma célula
                        x_root, y_root = c_frame.winfo_pointerxy()
                        hovered = c_frame.winfo_containing(x_root, y_root)
                        cur = hovered
                        while cur is not None:
                            if cur == c_frame:
                                return
                            cur = getattr(cur, "master", None)
                    except Exception:
                        pass
                    cb(False)

                for click_w in (cell, inner, top_bar, lbl_day, dots_frame, events_box):
                    click_w.bind("<Button-1>", lambda _e=None, d=day_iso: self._on_day_clicked(d))
                    click_w.bind("<Enter>", lambda _e=None, cb=_apply_cell_hover: cb(True), add="+")
                    click_w.bind("<Leave>", _on_cell_leave, add="+")

                self.day_buttons.append(cell)
                self.day_cells[day_iso] = {
                    "frame": cell,
                    "inner": inner,
                    "day_label": lbl_day,
                    "event_chips": event_chips,
                    "more_chip": more_chip_widget,
                    "events": events,
                    "is_today": is_today,
                    "is_selected": is_selected,
                    "is_current_month": is_current_month,
                    "base_bg": base_bg,
                    "border_color": border_color,
                }

    # ==========================================================================
    # EVENTOS E NAVEGAÇÃO
    # ==========================================================================

    def _on_day_clicked(self, date_iso: str):
        self.selected_date = date_iso
        dt = datetime.date.fromisoformat(date_iso)
        if dt.month != self.current_month or dt.year != self.current_year:
            self.current_month = dt.month
            self.current_year = dt.year
            if self.on_month_changed:
                self.on_month_changed(self.current_year, self.current_month)

        self._render_calendar()

        if self.on_date_selected:
            self.on_date_selected(date_iso)

    def _on_event_chip_clicked(self, date_iso: str, event_obj: Any):
        self._on_day_clicked(date_iso)
        if self.on_event_clicked:
            self.on_event_clicked(event_obj)

    def _on_more_chip_clicked(self, date_iso: str):
        self._on_day_clicked(date_iso)
        if self.on_more_clicked:
            self.on_more_clicked(date_iso)

    def _prev_month(self):
        if self.current_month == 1:
            self.current_month = 12
            self.current_year -= 1
        else:
            self.current_month -= 1

        if self.on_month_changed:
            self.on_month_changed(self.current_year, self.current_month)
        self._render_calendar()

    def _next_month(self):
        if self.current_month == 12:
            self.current_month = 1
            self.current_year += 1
        else:
            self.current_month += 1

        if self.on_month_changed:
            self.on_month_changed(self.current_year, self.current_month)
        self._render_calendar()

    def _go_today(self):
        today_iso = get_today_iso()
        self.select_date(today_iso)

    def _enter_edit_mode(self):
        """Ativa o modo de digitação direta de data no cabeçalho."""
        self.nav_mode_frame.pack_forget()
        self.edit_mode_frame.pack(fill="x", expand=True)

        sugestao = ""
        if self.selected_date:
            try:
                dt = datetime.date.fromisoformat(self.selected_date)
                sugestao = f"{dt.day:02d}/{dt.month:02d}/{dt.year}"
            except Exception:
                sugestao = f"{self.current_month:02d}/{self.current_year}"
        else:
            sugestao = f"{self.current_month:02d}/{self.current_year}"

        self.entry_date.configure(
            fg_color=self._palette["entry_bg"],
            text_color=self._palette["entry_fg"],
            border_color=self._palette["entry_border"],
            border_width=1,
        )
        self.entry_date.delete(0, "end")
        self.entry_date.insert(0, sugestao)
        if hasattr(self.entry_date, "_input_mask"):
            self.entry_date._input_mask.set_error_state(False)
        self.entry_date.select_range(0, "end")
        self.entry_date.focus_set()

    def _exit_edit_mode(self):
        """Retorna do modo de digitação para os botões de navegação normais."""
        self.edit_mode_frame.pack_forget()
        self.nav_mode_frame.pack(fill="x", expand=True)

    def _confirm_date_input(self):
        """Processa a data ou mês/ano digitado e navega até ele."""
        raw_val = self.entry_date.get()
        res = self._parse_calendar_jump(raw_val)
        if not res:
            self.entry_date.configure(border_color=config.COLORS["danger"], border_width=2)
            self.after(
                1500,
                lambda: self.entry_date.configure(
                    border_color=self._palette["entry_border"], border_width=1
                )
                if self.entry_date.winfo_exists()
                else None,
            )
            return

        if res["type"] == "date":
            self.select_date(res["iso"])
        elif res["type"] == "month":
            month_changed = (res["year"] != self.current_year or res["month"] != self.current_month)
            self.current_year = res["year"]
            self.current_month = res["month"]
            if month_changed and self.on_month_changed:
                self.on_month_changed(self.current_year, self.current_month)
            self._render_calendar()

        self._exit_edit_mode()

    def _parse_calendar_jump(self, text: str) -> Optional[dict]:
        """
        Interpreta formatos de data e mês/ano para navegação no calendário:
        - DD/MM/AAAA, DD/MM/AA, DD-MM-AAAA, DD.MM.AAAA, DD MM AAAA
        - AAAA-MM-DD
        - '15 de janeiro de 2025' ou '15 jan 2025'
        - MM/AAAA, MM-AAAA, MM AAAA
        - 'janeiro 2025' ou 'jan 2025'
        - AAAA (ano de 4 dígitos)
        """
        t = text.strip()
        if not t:
            return None

        # 1. Apenas ano (ex: 2026)
        if re.fullmatch(r"\d{4}", t):
            year = int(t)
            if 1900 <= year <= 2100:
                return {"type": "month", "year": year, "month": self.current_month}
            return None

        # 2. DD/MM/AAAA (ex: 15/01/2025 ou 15/1/25)
        m = re.fullmatch(r"(\d{1,2})[/\-\.\s](\d{1,2})[/\-\.\s](\d{2,4})", t)
        if m:
            day, month, year = int(m.group(1)), int(m.group(2)), int(m.group(3))
            if year < 100:
                year += 2000
            try:
                d = datetime.date(year, month, day)
                return {"type": "date", "iso": d.isoformat()}
            except ValueError:
                return None

        # 3. AAAA-MM-DD (ex: 2025-01-15)
        m = re.fullmatch(r"(\d{4})[/\-\.](\d{1,2})[/\-\.](\d{1,2})", t)
        if m:
            year, month, day = int(m.group(1)), int(m.group(2)), int(m.group(3))
            try:
                d = datetime.date(year, month, day)
                return {"type": "date", "iso": d.isoformat()}
            except ValueError:
                return None

        # 4. MM/AAAA (ex: 05/2025 ou 5/2025)
        m = re.fullmatch(r"(\d{1,2})[/\-\.\s](\d{2,4})", t)
        if m:
            month, year = int(m.group(1)), int(m.group(2))
            if year < 100:
                year += 2000
            if 1 <= month <= 12 and 1900 <= year <= 2100:
                return {"type": "month", "year": year, "month": month}
            return None

        # 5. Data com nome de mês (ex: '15 de janeiro de 2025' ou '15 jan 2025')
        m = re.fullmatch(
            r"(\d{1,2})\s*(?:de\s*)?([a-zA-ZçÇãÃáÁéÉíÍóÓúÚ]+)\s*(?:de\s*)?(\d{2,4})",
            t,
            re.IGNORECASE,
        )
        if m:
            day = int(m.group(1))
            m_str = m.group(2).lower()
            year = int(m.group(3))
            if year < 100:
                year += 2000
            for idx, mes in enumerate(MESES_PT):
                if mes.lower().startswith(m_str):
                    try:
                        d = datetime.date(year, idx + 1, day)
                        return {"type": "date", "iso": d.isoformat()}
                    except ValueError:
                        return None

        # 6. Mês por extenso + ano (ex: 'outubro 2025' ou 'out 2025')
        parts = t.lower().split()
        if len(parts) == 2 and parts[1].isdigit():
            m_str, y_str = parts[0], int(parts[1])
            if y_str < 100:
                y_str += 2000
            for idx, mes in enumerate(MESES_PT):
                if mes.lower().startswith(m_str):
                    return {"type": "month", "year": y_str, "month": idx + 1}

        return None

    def select_date(self, date_iso: str):
        """Seleciona programaticamente uma data e atualiza a exibição."""
        self.selected_date = date_iso
        try:
            dt = datetime.date.fromisoformat(date_iso)
            month_changed = (dt.month != self.current_month or dt.year != self.current_year)
            self.current_month = dt.month
            self.current_year = dt.year
            if month_changed and self.on_month_changed:
                self.on_month_changed(self.current_year, self.current_month)
        except Exception:
            pass

        self._render_calendar()
        if self.on_date_selected:
            self.on_date_selected(date_iso)

    def set_dates_with_notes(self, dates: Set[str]):
        """Atualiza a lista de datas que possuem anotações e re-renderiza o calendário."""
        self.dates_with_notes = set(dates)
        self._render_calendar()

    def set_month_events(self, events_by_date: Dict[str, List[Any]]):
        """
        Atualiza o mapa completo `{date_iso: [CalendarEvent, ...]}` com notas,
        agendamentos e tarefas e re-renderiza a grade do calendário.
        """
        self.events_by_date = {k: list(v) for k, v in (events_by_date or {}).items()}
        self.dates_with_notes = {
            d_iso
            for d_iso, evs in self.events_by_date.items()
            if any(getattr(e, "event_type", "") == "note" for e in evs)
        }
        self._render_calendar()
