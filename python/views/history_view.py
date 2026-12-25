import datetime
import tkinter as tk
from typing import Any, Callable, Dict, List, Optional, Tuple
import customtkinter as ctk

import config
from database.connection import get_data_fingerprint
from models.user import User
from services.calendar_service import CalendarEvent, CalendarService
from services.diary_service import DiaryService
from services.image_service import ImageService, extract_image_paths_from_formatting
from services.schedule_service import ScheduleService
from services.task_service import TaskService
from utils.date_utils import format_date_br, format_date_long_br, get_today_iso, MESES_PT
from utils.rich_text import RichTextController
from utils.syntax_highlighter import (
    auto_highlight_content,
    clear_syntax_tags,
    configure_syntax_tags,
)
from utils.theme_manager import (
    apply_global_fonts_to_tree,
    apply_theme_to_textbox,
    build_calendar_palette,
    get_ui_font,
)
from views.components.calendar_dialogs import DayEventsDialog, ScheduleDetailDialog
from views.components.calendar_widget import CalendarWidget
from views.components.dialogs import DiaryNoteReaderDialog, show_message
from views.components.note_images import EditorImageManager
from views.components.task_dialogs import TaskDetailDialog, TaskFormDialog


_FILTER_SPECS = [
    ("all", "Todos"),
    ("note", "📝 Notas"),
    ("schedule", "⏰ Agendamentos"),
    ("task", "✅ Tarefas"),
]


class HistoryView(ctk.CTkFrame):
    """
    Tela Centralizada de Calendário e Histórico.
    Reúne em um único local:
    - Notas do Diário (diaries)
    - Agendamentos programados (schedules + tarefas com horário/lembretes)
    - Tarefas com controle de status, histórico e andamento (tarefas)
    Totalmente integrada ao sistema de temas (Claro, Escuro e Personalizados)
    e com atualização automática ao criar, editar, concluir ou excluir registros.
    """

    def __init__(
        self,
        master,
        current_user: User,
        diary_service: DiaryService,
        on_open_diary_date: Callable[[str, Optional[int]], None],
        initial_date_iso: Optional[str] = None,
        schedule_service: Optional[ScheduleService] = None,
        task_service: Optional[TaskService] = None,
        initial_filter: str = "all",
        initial_showing_single_day: bool = False,
    ):
        super().__init__(master, fg_color="transparent")
        self.current_user = current_user
        self.diary_service = diary_service
        self.on_open_diary_date = on_open_diary_date

        db_path = diary_service.db_path
        self.schedule_service = schedule_service or ScheduleService(db_path=db_path)
        self.task_service = task_service or TaskService(db_path=db_path)
        self.calendar_service = CalendarService(
            db_path=db_path,
            diary_service=self.diary_service,
            schedule_service=self.schedule_service,
            task_service=self.task_service,
        )

        self.selected_date_iso = initial_date_iso or get_today_iso()
        try:
            dt = datetime.date.fromisoformat(self.selected_date_iso)
        except Exception:
            self.selected_date_iso = get_today_iso()
            dt = datetime.date.fromisoformat(self.selected_date_iso)

        self.current_year = dt.year
        self.current_month = dt.month
        self.event_filter: str = initial_filter if initial_filter in ("all", "note", "schedule", "task") else "all"
        self._showing_single_day: bool = bool(initial_showing_single_day)

        self._events_by_date: Dict[str, List[CalendarEvent]] = {}
        self._all_month_events_unfiltered: Dict[str, List[CalendarEvent]] = {}
        self._filter_buttons: Dict[str, ctk.CTkButton] = {}
        self._palette: Dict[str, str] = build_calendar_palette()
        self._last_data_fingerprint: Optional[Tuple[Any, ...]] = None
        self._month_render_token: int = 0
        self._month_render_job_id: Optional[str] = None

        # Referências de diálogos filhos abertos (para atualização de dados e temas)
        self._reader_dialog: Optional[DiaryNoteReaderDialog] = None
        self._task_detail_dialog: Optional[TaskDetailDialog] = None
        self._schedule_detail_dialog: Optional[ScheduleDetailDialog] = None
        self._day_events_dialog: Optional[DayEventsDialog] = None

        self._preview_image_service = ImageService(db_path=self.diary_service.db_path)
        self._preview_image_manager: Optional[EditorImageManager] = None
        self._preview_rich_text: Optional[RichTextController] = None
        self.txt_day_preview: Optional[ctk.CTkTextbox] = None

        self._build_ui()
        self._refresh_month_data(self.current_year, self.current_month)

    def pause_background_tasks(self):
        """Cancela lotes pendentes de renderização quando a tela é ocultada em cache."""
        self._month_render_token += 1
        if self._month_render_job_id is not None:
            try:
                self.after_cancel(self._month_render_job_id)
            except Exception:
                pass
            self._month_render_job_id = None

    def destroy(self):
        self.pause_background_tasks()
        for dlg_attr in (
            "_reader_dialog",
            "_task_detail_dialog",
            "_schedule_detail_dialog",
            "_day_events_dialog",
        ):
            dlg = getattr(self, dlg_attr, None)
            if dlg is not None:
                try:
                    if dlg.winfo_exists():
                        dlg.destroy()
                except Exception:
                    pass
                setattr(self, dlg_attr, None)
        super().destroy()

    # ==========================================================================
    # CONSTRUÇÃO DA INTERFACE
    # ==========================================================================

    def _build_ui(self):
        pal = self._palette

        # 1. Cabeçalho superior (título, resumo mensal e filtros por tipo)
        self.header_card = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.header_card.pack(fill="x", padx=18, pady=(14, 10))

        header_left = ctk.CTkFrame(self.header_card, fg_color="transparent")
        header_left.pack(side="left", fill="x", expand=True, padx=14, pady=10)

        self.lbl_title = ctk.CTkLabel(
            header_left,
            text="📅 Calendário e Histórico de Rotina",
            font=get_ui_font(size_delta=5, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_title.pack(fill="x", anchor="w")

        self.lbl_month_summary = ctk.CTkLabel(
            header_left,
            text="",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        self.lbl_month_summary.pack(fill="x", anchor="w", pady=(2, 0))

        # Filtros rápidos por tipo de registro
        self.filter_bar = ctk.CTkFrame(self.header_card, fg_color="transparent")
        self.filter_bar.pack(side="right", padx=14, pady=10)

        self._filter_buttons.clear()
        for key, label in _FILTER_SPECS:
            btn = ctk.CTkButton(
                self.filter_bar,
                text=label,
                height=30,
                width=0,
                corner_radius=8,
                font=get_ui_font(size_delta=-1, weight="bold"),
                command=lambda k=key: self._set_event_filter(k),
            )
            btn.pack(side="left", padx=3)
            self._filter_buttons[key] = btn
        self._style_filter_buttons()

        # 2. Container Principal em Grid de 2 Colunas (Calendário | Painel do Dia/Mês)
        self.body_frame = ctk.CTkFrame(self, fg_color="transparent")
        self.body_frame.pack(fill="both", expand=True, padx=18, pady=(0, 14))
        self.body_frame.grid_rowconfigure(0, weight=1)
        self.body_frame.grid_columnconfigure(0, weight=13, minsize=460)
        self.body_frame.grid_columnconfigure(1, weight=9, minsize=340)

        # Coluna Esquerda: Calendário mensal expandido com notas, agendamentos e tarefas
        self.left_col = ctk.CTkFrame(self.body_frame, fg_color="transparent")
        self.left_col.grid(row=0, column=0, sticky="nsew", padx=(0, 10))

        self.calendar_widget = CalendarWidget(
            self.left_col,
            on_date_selected=self._on_calendar_date_selected,
            on_month_changed=self._on_calendar_month_changed,
            on_event_clicked=self._open_calendar_event,
            on_more_clicked=self._open_day_events_dialog,
            selected_date_iso=self.selected_date_iso,
            max_visible_events=3,
            show_legend=True,
            defer_render=True,
        )
        self.calendar_widget.pack(fill="both", expand=True)

        # Coluna Direita: Painel de Detalhes do Dia Selecionado ou Resumo Cronológico do Mês
        self.right_col = ctk.CTkFrame(
            self.body_frame,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.right_col.grid(row=0, column=1, sticky="nsew")

        # Cabeçalho do painel direito
        self.month_header_frame = ctk.CTkFrame(self.right_col, fg_color="transparent")
        self.month_header_frame.pack(fill="x", padx=14, pady=(12, 6))

        self.lbl_month_entries = ctk.CTkLabel(
            self.month_header_frame,
            text="",
            font=get_ui_font(size_delta=2, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
            justify="left",
            wraplength=310,
        )
        self.lbl_month_entries.pack(side="left", fill="x", expand=True)

        self.btn_show_all_month = ctk.CTkButton(
            self.month_header_frame,
            text="📅 Ver Mês",
            width=102,
            height=28,
            corner_radius=8,
            font=get_ui_font(size_delta=-2, weight="bold"),
            fg_color=pal["nav_btn_bg"],
            hover_color=pal["nav_btn_hover"],
            text_color=pal["nav_btn_fg"],
            command=self._show_all_month_entries,
        )

        # Sub-cabeçalho com status/contagem da data selecionada e ações rápidas
        self.day_actions_bar = ctk.CTkFrame(
            self.right_col,
            corner_radius=10,
            fg_color=pal["legend_bg"],
            border_width=1,
            border_color=pal["cell_border"],
        )
        self.day_actions_bar.pack(fill="x", padx=12, pady=(0, 8))

        self.lbl_detail_status = ctk.CTkLabel(
            self.day_actions_bar,
            text="",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            anchor="w",
            justify="left",
            wraplength=340,
        )
        self.lbl_detail_status.pack(fill="x", padx=10, pady=(8, 6))

        btns_row = ctk.CTkFrame(self.day_actions_bar, fg_color="transparent")
        btns_row.pack(fill="x", padx=10, pady=(0, 8))

        self.btn_open_selected = ctk.CTkButton(
            btns_row,
            text="📝 Nota do Dia",
            height=30,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=pal["note_accent"],
            hover_color=pal["note_btn_hover"],
            text_color=pal["note_badge_fg"],
            command=self._on_open_current_selected,
        )
        self.btn_open_selected.pack(side="left", fill="x", expand=True, padx=(0, 4))

        self.btn_new_task_day = ctk.CTkButton(
            btns_row,
            text="➕ Tarefa / Agend.",
            height=30,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=pal["today_btn_bg"],
            hover_color=pal["today_btn_hover"],
            text_color=pal["today_btn_fg"],
            command=self._handle_new_task_for_selected_day,
        )
        self.btn_new_task_day.pack(side="right", fill="x", expand=True, padx=(4, 0))

        # Área rolável do painel direito para o Resumo Cronológico do Mês
        self.month_list_container = ctk.CTkFrame(self.right_col, fg_color="transparent")
        self.month_list_container.pack(fill="both", expand=True, padx=8, pady=(0, 10))

        self.entries_scroll = ctk.CTkScrollableFrame(
            self.month_list_container,
            fg_color="transparent",
        )
        self.entries_scroll.pack(fill="both", expand=True)

        # Container dedicado para a visão completa de um dia específico (Notas, Agendamentos e Tarefas)
        self.day_preview_frame = ctk.CTkFrame(self.right_col, fg_color="transparent")
        self.day_items_scroll = ctk.CTkScrollableFrame(
            self.day_preview_frame,
            fg_color="transparent",
        )
        self.day_items_scroll.pack(fill="both", expand=True)

    # ==========================================================================
    # FILTROS, CARREGAMENTO E ATUALIZAÇÃO AUTOMÁTICA
    # ==========================================================================

    def _style_filter_buttons(self):
        pal = self._palette
        for key, btn in self._filter_buttons.items():
            is_active = (key == self.event_filter)
            if is_active:
                if key == "note":
                    bg, fg = pal["note_accent"], pal["note_badge_fg"]
                elif key == "schedule":
                    bg, fg = pal["schedule_accent"], pal["schedule_badge_fg"]
                elif key == "task":
                    bg, fg = pal["task_accent"], pal["task_badge_fg"]
                else:
                    bg, fg = pal["today_btn_bg"], pal["today_btn_fg"]
                btn.configure(
                    fg_color=bg,
                    hover_color=bg,
                    text_color=fg,
                    border_width=0,
                    font=get_ui_font(size_delta=-1, weight="bold"),
                )
            else:
                btn.configure(
                    fg_color=pal["nav_btn_bg"],
                    hover_color=pal["nav_btn_hover"],
                    text_color=pal["nav_btn_fg"],
                    border_width=1,
                    border_color=pal["cell_border"],
                    font=get_ui_font(size_delta=-1, weight="normal"),
                )

    def _set_event_filter(self, filter_key: str):
        if filter_key not in ("all", "note", "schedule", "task"):
            return
        if self.event_filter == filter_key:
            return
        self.event_filter = filter_key
        self._style_filter_buttons()
        self._refresh_month_data(self.current_year, self.current_month)

    def _compute_data_fingerprint(self) -> Tuple[Any, ...]:
        return get_data_fingerprint(
            self.diary_service.db_path,
            self.current_user.id,
            ("diaries", "tarefas", "schedules"),
        )

    def on_view_activated(
        self,
        initial_date: Optional[str] = None,
        event_filter: Optional[str] = None,
        showing_single_day: Optional[bool] = None,
        **_kwargs,
    ):
        """
        Chamado pelo MainWindow ao reexibir a tela em cache.
        Só recarrega o calendário se algum parâmetro mudou ou se houve alteração real
        em notas, tarefas ou agendamentos no SQLite (< 1 ms quando nada mudou).
        """
        if not self.winfo_exists():
            return

        need_refresh = False
        if event_filter in ("all", "note", "schedule", "task") and event_filter != self.event_filter:
            self.event_filter = event_filter
            self._style_filter_buttons()
            need_refresh = True

        if initial_date:
            try:
                dt = datetime.date.fromisoformat(initial_date)
                if initial_date != self.selected_date_iso:
                    self.selected_date_iso = initial_date
                    self.calendar_widget.selected_date = initial_date
                    need_refresh = True
                if dt.year != self.current_year or dt.month != self.current_month:
                    self.current_year = dt.year
                    self.current_month = dt.month
                    need_refresh = True
            except Exception:
                pass

        if showing_single_day is not None:
            if bool(showing_single_day) != self._showing_single_day:
                self._showing_single_day = bool(showing_single_day)
                need_refresh = True
        elif initial_date and self._showing_single_day:
            # Quando navega explicitamente com initial_date sem pedir visão de dia único,
            # restaura o modo padrão de listagem mensal (compatível com __init__).
            self._showing_single_day = False
            need_refresh = True

        if not need_refresh:
            curr_fp = self._compute_data_fingerprint()
            if curr_fp != self._last_data_fingerprint:
                need_refresh = True

        if need_refresh:
            self._refresh_month_data(self.current_year, self.current_month)

    def refresh(self):
        """Recarrega todos os dados do mês atual (chamado em eventos de background ou mutações)."""
        if not self.winfo_exists():
            return
        self._refresh_month_data(self.current_year, self.current_month)

    def _on_calendar_data_mutated(self):
        """Callback central acionado após criar, editar, concluir ou excluir nota/agendamento/tarefa."""
        if not self.winfo_exists():
            return
        self._refresh_month_data(self.current_year, self.current_month)
        if self._day_events_dialog is not None:
            try:
                if self._day_events_dialog.winfo_exists():
                    self._day_events_dialog.reload()
            except Exception:
                pass

    def _refresh_month_data(self, year: int, month: int):
        self.current_year = year
        self.current_month = month

        # Garante que o calendário esteja sincronizado com o mês/ano solicitado
        self.calendar_widget.current_year = year
        self.calendar_widget.current_month = month
        start_vis, end_vis = self.calendar_widget.get_visible_date_range()

        # Carrega visão completa (sem filtro) para resumo do cabeçalho + visão filtrada para exibição
        self._last_data_fingerprint = self._compute_data_fingerprint()
        self._all_month_events_unfiltered = self.calendar_service.get_events_for_range(
            user_id=self.current_user.id,
            start_date_iso=start_vis,
            end_date_iso=end_vis,
            event_filter="all",
        )
        if self.event_filter == "all":
            self._events_by_date = self._all_month_events_unfiltered
        else:
            self._events_by_date = {
                d_iso: [e for e in evs if e.event_type == self.event_filter]
                for d_iso, evs in self._all_month_events_unfiltered.items()
                if any(e.event_type == self.event_filter for e in evs)
            }

        self.calendar_widget.set_month_events(self._events_by_date)

        # Atualiza o resumo mensal no cabeçalho
        month_prefix = f"{year:04d}-{month:02d}-"
        counts = CalendarService.summarize_events(
            self._all_month_events_unfiltered, month_prefix=month_prefix
        )
        nome_mes = MESES_PT[month - 1]
        self.lbl_month_summary.configure(
            text=(
                f"{nome_mes} de {year}:  "
                f"📝 {counts['note']} nota(s)  •  "
                f"⏰ {counts['schedule']} agendamento(s)  •  "
                f"✅ {counts['task']} tarefa(s)"
            )
        )

        # Atualiza o painel direito (dia selecionado ou lista cronológica do mês)
        if self._showing_single_day:
            self._render_selected_day_panel(self.selected_date_iso)
        else:
            self._render_month_entries(year, month)

    def _on_calendar_date_selected(self, date_iso: str):
        self.selected_date_iso = date_iso
        self._showing_single_day = True
        dt = datetime.date.fromisoformat(date_iso)
        if dt.year != self.current_year or dt.month != self.current_month:
            self._refresh_month_data(dt.year, dt.month)
        else:
            self._render_selected_day_panel(date_iso)

    def _on_calendar_month_changed(self, year: int, month: int):
        self._showing_single_day = False
        self._refresh_month_data(year, month)

    def _show_all_month_entries(self):
        self._showing_single_day = False
        self._render_month_entries(self.current_year, self.current_month)

    # ==========================================================================
    # RENDERIZAÇÃO DO PAINEL DO DIA SELECIONADO
    # ==========================================================================

    def _clear_right_scroll(self, target_scroll=None):
        self.txt_day_preview = None
        self._preview_image_manager = None
        self._preview_rich_text = None
        container = target_scroll if target_scroll is not None else self.entries_scroll
        for widget in container.winfo_children():
            try:
                widget.destroy()
            except Exception:
                pass

    def _get_events_for_date_fresh(self, date_iso: str) -> List[CalendarEvent]:
        if date_iso in self._events_by_date:
            return list(self._events_by_date[date_iso])
        return self.calendar_service.get_events_for_date(
            user_id=self.current_user.id,
            date_iso=date_iso,
            event_filter=self.event_filter,
        )

    def _render_selected_day_panel(self, date_iso: str):
        """Exibe na coluna direita todos os registros (Notas, Agendamentos e Tarefas) da data selecionada."""
        self.month_list_container.pack_forget()
        if not self.day_preview_frame.winfo_manager():
            self.day_preview_frame.pack(fill="both", expand=True, padx=8, pady=(0, 10))
        self._clear_right_scroll(self.day_items_scroll)
        pal = self._palette

        if not self.btn_show_all_month.winfo_manager():
            self.btn_show_all_month.pack(side="right", padx=(6, 0))
        if not self.day_actions_bar.winfo_manager():
            self.day_actions_bar.pack(
                fill="x", padx=12, pady=(0, 8), before=self.day_preview_frame
            )

        date_br = format_date_br(date_iso)
        long_date = format_date_long_br(date_iso)
        is_today = (date_iso == get_today_iso())
        today_tag = "  •  Hoje" if is_today else ""
        self.lbl_month_entries.configure(text=f"{long_date}{today_tag}")

        # Busca registros completos da data (respeitando filtro na listagem, mas informando contadores)
        all_day_events = self.calendar_service.get_events_for_date(
            user_id=self.current_user.id,
            date_iso=date_iso,
            event_filter="all",
        )
        filtered_events = (
            all_day_events
            if self.event_filter == "all"
            else [e for e in all_day_events if e.event_type == self.event_filter]
        )

        n_notes = sum(1 for e in all_day_events if e.event_type == "note")
        n_sched = sum(1 for e in all_day_events if e.event_type == "schedule")
        n_tasks = sum(1 for e in all_day_events if e.event_type == "task")

        if all_day_events:
            self.lbl_detail_status.configure(
                text=f"Resumo do dia {date_br}:  📝 {n_notes} nota  •  ⏰ {n_sched} agend.  •  ✅ {n_tasks} tarefa(s)",
                text_color=pal["legend_fg"],
            )
        else:
            self.lbl_detail_status.configure(
                text=f"⚪ Nenhum registro em {date_br}. Crie uma nota, agendamento ou tarefa abaixo.",
                text_color=config.COLORS["text_muted"],
            )

        self.btn_open_selected.configure(
            text="📖 Abrir Nota" if n_notes else "📝 Criar Nota"
        )

        schedules_list = [e for e in filtered_events if e.event_type == "schedule"]
        tasks_list = [e for e in filtered_events if e.event_type == "task"]
        note_events = [e for e in filtered_events if e.event_type == "note"]

        # 1. Seção: Agendamentos do Dia
        if schedules_list:
            self._build_section_header(
                self.day_items_scroll,
                f"⏰ Agendamentos ({len(schedules_list)})",
                pal["schedule_accent"],
            )
            for ev in schedules_list:
                self._build_event_card(self.day_items_scroll, ev, show_date=False)

        # 2. Seção: Tarefas do Dia
        if tasks_list:
            self._build_section_header(
                self.day_items_scroll,
                f"✅ Tarefas ({len(tasks_list)})",
                pal["task_accent"],
            )
            for ev in tasks_list:
                self._build_event_card(self.day_items_scroll, ev, show_date=False)

        # 3. Seção: Anotação do Dia (com pré-visualização rica preservada!)
        if self.event_filter in ("all", "note"):
            self._build_section_header(
                self.day_items_scroll,
                "📝 Anotação do Dia",
                pal["note_accent"],
            )
            self._build_day_note_preview_card(
                self.day_items_scroll,
                date_iso,
                note_events[0] if note_events else None,
            )

        # Mensagem caso um filtro específico (schedule/task) esteja vazio neste dia
        if self.event_filter in ("schedule", "task") and not filtered_events:
            kind_lbl = "agendamento" if self.event_filter == "schedule" else "tarefa"
            ctk.CTkLabel(
                self.day_items_scroll,
                text=f"Nenhum(a) {kind_lbl} encontrado(a) em {date_br}.",
                font=get_ui_font(size_delta=0),
                text_color=config.COLORS["text_muted"],
                wraplength=320,
            ).pack(pady=30, padx=12)

    def _build_section_header(self, parent, title: str, accent_hex: str):
        row = ctk.CTkFrame(parent, fg_color="transparent")
        row.pack(fill="x", padx=4, pady=(8, 3))

        bar = ctk.CTkFrame(row, width=4, height=16, corner_radius=2, fg_color=accent_hex)
        bar.pack(side="left", padx=(0, 6))
        bar.pack_propagate(False)

        ctk.CTkLabel(
            row,
            text=title,
            font=get_ui_font(size_delta=0, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(side="left", fill="x", expand=True)

    def _build_day_note_preview_card(
        self,
        parent,
        date_iso: str,
        note_event: Optional[CalendarEvent],
    ):
        """Renderiza o card de anotação do dia preservando a pré-visualização rica e imagens."""
        pal = self._palette
        entry = (
            note_event.raw_obj
            if (note_event is not None and note_event.raw_obj is not None)
            else self.diary_service.get_entry_by_date(self.current_user.id, date_iso)
        )
        entry_imgs = (
            extract_image_paths_from_formatting(getattr(entry, "formatting_json", ""))
            if entry
            else []
        )
        has_content = bool(entry and ((entry.content or "").strip() or entry_imgs))

        card = ctk.CTkFrame(
            parent,
            corner_radius=10,
            fg_color=config.COLORS["card_dark_alt"],
            border_width=1,
            border_color=pal["note_accent"] if has_content else config.COLORS["border_dark"],
        )
        card.pack(fill="x", padx=4, pady=(2, 8))

        if not has_content:
            row = ctk.CTkFrame(card, fg_color="transparent")
            row.pack(fill="x", padx=12, pady=10)
            ctk.CTkLabel(
                row,
                text="Nenhuma anotação registrada nesta data.",
                font=get_ui_font(size_delta=-1),
                text_color=config.COLORS["text_muted"],
                anchor="w",
            ).pack(side="left", fill="x", expand=True)
            ctk.CTkButton(
                row,
                text="📝 Criar",
                width=78,
                height=26,
                corner_radius=6,
                font=get_ui_font(size_delta=-2, weight="bold"),
                fg_color=pal["note_accent"],
                hover_color=pal["note_btn_hover"],
                text_color=pal["note_badge_fg"],
                command=lambda d=date_iso: self._open_date(d),
            ).pack(side="right")
            return

        top = ctk.CTkFrame(card, fg_color="transparent")
        top.pack(fill="x", padx=10, pady=(8, 4))

        words = len(entry.content.split()) if (entry.content or "").strip() else 0
        img_info = (
            f" | 🖼️ {len(entry_imgs)} {'imagem' if len(entry_imgs) == 1 else 'imagens'}"
            if entry_imgs
            else ""
        )
        ctk.CTkLabel(
            top,
            text=f"🟢 {words} palavras{img_info}",
            font=get_ui_font(size_delta=-2, weight="bold"),
            text_color=pal["note_fg"],
            fg_color=pal["note_bg"],
            corner_radius=6,
            padx=7,
            pady=2,
        ).pack(side="left")

        ctk.CTkButton(
            top,
            text="📖 Abrir / Editar",
            width=110,
            height=26,
            corner_radius=6,
            font=get_ui_font(size_delta=-2, weight="bold"),
            fg_color=pal["note_accent"],
            hover_color=pal["note_btn_hover"],
            text_color=pal["note_badge_fg"],
            command=lambda d=date_iso: self._open_date(d),
        ).pack(side="right")

        self.txt_day_preview = ctk.CTkTextbox(
            card,
            height=190,
            corner_radius=8,
            fg_color=config.COLORS["card_dark"],
            text_color=config.COLORS["text_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
            font=get_ui_font(size_delta=0),
            wrap="word",
        )
        self.txt_day_preview.pack(fill="x", padx=10, pady=(2, 10))
        configure_syntax_tags(self.txt_day_preview._textbox, force=True)
        apply_theme_to_textbox(self.txt_day_preview)

        self._preview_image_manager = EditorImageManager(
            self.txt_day_preview,
            image_service=self._preview_image_service,
            read_only=True,
            max_width=320,
            max_height=180,
        )
        self._preview_rich_text = RichTextController(self.txt_day_preview, default_size=13)

        self.txt_day_preview.configure(state="normal")
        self.txt_day_preview.insert("1.0", entry.content or "")
        auto_highlight_content(self.txt_day_preview)
        self._preview_rich_text.load(getattr(entry, "formatting_json", ""))
        self.txt_day_preview.configure(state="disabled")

        top.bind("<Double-Button-1>", lambda _e, d=date_iso: self._open_date(d))

    # ==========================================================================
    # RENDERIZAÇÃO DO RESUMO CRONOLÓGICO DO MÊS
    # ==========================================================================

    def _render_month_entries(self, year: int, month: int):
        """Lista cronologicamente todas as Notas, Agendamentos e Tarefas do mês atual (renderização progressiva leve)."""
        self.pause_background_tasks()
        self.day_preview_frame.pack_forget()
        self.btn_show_all_month.pack_forget()
        self.day_actions_bar.pack_forget()
        if not self.month_list_container.winfo_manager():
            self.month_list_container.pack(fill="both", expand=True, padx=8, pady=(0, 10))
        self._clear_right_scroll(self.entries_scroll)

        nome_mes = MESES_PT[month - 1]
        month_prefix = f"{year:04d}-{month:02d}-"
        month_dates = sorted(
            d for d in self._events_by_date.keys() if d.startswith(month_prefix)
        )
        flat_plan: List[Tuple[str, Any]] = []
        total_items = 0
        for d_iso in month_dates:
            day_evs = self._events_by_date.get(d_iso, [])
            if not day_evs:
                continue
            flat_plan.append(("header", d_iso))
            for ev in day_evs:
                flat_plan.append(("event", ev))
                total_items += 1

        filter_desc = {
            "all": "Registros",
            "note": "Notas",
            "schedule": "Agendamentos",
            "task": "Tarefas",
        }.get(self.event_filter, "Registros")

        self.lbl_month_entries.configure(
            text=f"{filter_desc} em {nome_mes} de {year} ({total_items})"
        )

        if total_items == 0:
            ctk.CTkLabel(
                self.entries_scroll,
                text=f"Nenhum registro encontrado em {nome_mes} de {year}.",
                font=get_ui_font(size_delta=0),
                text_color=config.COLORS["text_muted"],
            ).pack(pady=40, padx=12)
            return

        pal = self._palette
        fam = self.calendar_widget._get_font_family()
        scroll_bg = pal["calendar_bg"]
        token = self._month_render_token

        def _render_entry(kind: str, payload: Any):
            if kind == "header":
                d_iso = payload
                day_lbl = f"📅 {format_date_br(d_iso)} — {format_date_long_br(d_iso).split(',')[0]}"
                lbl = tk.Label(
                    self.entries_scroll,
                    text=day_lbl,
                    bg=scroll_bg,
                    fg=pal["muted_fg"],
                    font=(fam, 9, "bold"),
                    anchor="w",
                )
                lbl.pack(fill="x", padx=6, pady=(8, 2))
            else:
                self._build_event_card(self.entries_scroll, payload, show_date=False)

        # Renderiza o primeiro lote imediatamente e o restante em lotes curtos sem travar a UI
        initial_sync = 24
        for kind, payload in flat_plan[:initial_sync]:
            _render_entry(kind, payload)

        if len(flat_plan) > initial_sync:
            def _render_next(start_idx: int):
                self._month_render_job_id = None
                if token != self._month_render_token or not self.winfo_exists():
                    return
                end_idx = min(len(flat_plan), start_idx + 16)
                for kind, payload in flat_plan[start_idx:end_idx]:
                    _render_entry(kind, payload)
                if end_idx < len(flat_plan):
                    self._month_render_job_id = self.after(1, lambda: _render_next(end_idx))

            self._month_render_job_id = self.after(1, lambda: _render_next(initial_sync))

    # ==========================================================================
    # CARD UNIVERSAL DE EVENTO (NOTA / AGENDAMENTO / TAREFA) — LEVE EM TK NATIVO
    # ==========================================================================

    def _build_event_card(self, parent, ev: CalendarEvent, show_date: bool = False):
        pal = self._palette
        fam = self.calendar_widget._get_font_family()

        if ev.event_type == "note":
            acc, badge_fg = pal["note_accent"], pal["note_badge_fg"]
            action_lbl = "📖 Abrir"
        elif ev.is_completed or ev.is_canceled:
            acc, badge_fg = pal["done_accent"], "#FFFFFF"
            action_lbl = "🔍 Detalhes"
        elif ev.is_overdue:
            acc, badge_fg = pal["overdue_accent"], pal["overdue_badge_fg"]
            action_lbl = "🔍 Detalhes"
        elif ev.event_type == "schedule":
            acc, badge_fg = pal["schedule_accent"], pal["schedule_badge_fg"]
            action_lbl = "🔍 Detalhes"
        else:
            acc, badge_fg = pal["task_accent"], pal["task_badge_fg"]
            action_lbl = "🔍 Detalhes"

        normal_bg = pal["legend_bg"]
        hover_bg = pal["cell_hover_bg"]
        text_fg = pal["day_number_fg"]
        muted_fg = pal["muted_fg"]

        card = tk.Frame(
            parent,
            bg=normal_bg,
            bd=0,
            highlightthickness=1,
            highlightbackground=acc,
            highlightcolor=acc,
            cursor="hand2",
        )
        card.pack(fill="x", padx=4, pady=3)

        stripe = tk.Frame(card, bg=acc, width=4, bd=0, highlightthickness=0, cursor="hand2")
        stripe.pack(side="left", fill="y")

        body = tk.Frame(card, bg=normal_bg, bd=0, highlightthickness=0, cursor="hand2")
        body.pack(side="left", fill="both", expand=True, padx=8, pady=6)

        top_row = tk.Frame(body, bg=normal_bg, bd=0, highlightthickness=0, cursor="hand2")
        top_row.pack(fill="x", pady=(0, 3))

        lbl_badge = tk.Label(
            top_row,
            text=f"{ev.icon} {ev.type_label}",
            bg=acc,
            fg=badge_fg,
            font=(fam, 8, "bold"),
            padx=6,
            pady=1,
            cursor="hand2",
        )
        lbl_badge.pack(side="left", padx=(0, 5))

        sync_bg_widgets = [card, body, top_row]
        clickable = [card, stripe, body, top_row, lbl_badge]

        if show_date:
            lbl_d = tk.Label(
                top_row,
                text=format_date_br(ev.date_iso),
                bg=normal_bg,
                fg=muted_fg,
                font=(fam, 8, "bold"),
                cursor="hand2",
            )
            lbl_d.pack(side="left", padx=(0, 5))
            sync_bg_widgets.append(lbl_d)
            clickable.append(lbl_d)

        if ev.time_str:
            lbl_tm = tk.Label(
                top_row,
                text=f"🕒 {ev.time_str}",
                bg=pal["calendar_bg"],
                fg=text_fg,
                font=(fam, 8, "bold"),
                padx=5,
                pady=1,
                cursor="hand2",
            )
            lbl_tm.pack(side="left", padx=(0, 5))
            clickable.append(lbl_tm)

        if ev.status_label:
            lbl_st = tk.Label(
                top_row,
                text=ev.status_label,
                bg=normal_bg,
                fg=pal["overdue_accent"] if ev.is_overdue else muted_fg,
                font=(fam, 8),
                cursor="hand2",
            )
            lbl_st.pack(side="left", padx=(0, 5))
            sync_bg_widgets.append(lbl_st)
            clickable.append(lbl_st)

        if ev.history_count > 0 and ev.source in ("task", "task_reminder"):
            lbl_hc = tk.Label(
                top_row,
                text=f"📜 {ev.history_count}",
                bg=normal_bg,
                fg=muted_fg,
                font=(fam, 8, "bold"),
                cursor="hand2",
            )
            lbl_hc.pack(side="left", padx=(0, 4))
            sync_bg_widgets.append(lbl_hc)
            clickable.append(lbl_hc)

        btn_act = tk.Button(
            top_row,
            text=action_lbl,
            bg=acc,
            fg=badge_fg,
            activebackground=pal["today_btn_hover"],
            activeforeground=pal["today_btn_fg"],
            font=(fam, 8, "bold"),
            relief="flat",
            bd=0,
            padx=8,
            pady=2,
            cursor="hand2",
            command=lambda item=ev: self._open_calendar_event(item),
        )
        btn_act.pack(side="right")

        lbl_title = tk.Label(
            body,
            text=ev.title,
            bg=normal_bg,
            fg=text_fg,
            font=(fam, 10, "bold"),
            wraplength=310,
            justify="left",
            anchor="w",
            cursor="hand2",
        )
        lbl_title.pack(fill="x", pady=(1, 1 if ev.subtitle else 0))
        sync_bg_widgets.append(lbl_title)
        clickable.append(lbl_title)

        if ev.subtitle:
            lbl_sub = tk.Label(
                body,
                text=ev.subtitle,
                bg=normal_bg,
                fg=muted_fg,
                font=(fam, 8),
                wraplength=310,
                justify="left",
                anchor="w",
                cursor="hand2",
            )
            lbl_sub.pack(fill="x", pady=(1, 0))
            sync_bg_widgets.append(lbl_sub)
            clickable.append(lbl_sub)

        def _set_bg(target_bg: str, widgets=sync_bg_widgets):
            for sw in widgets:
                try:
                    if sw.winfo_exists():
                        sw.configure(bg=target_bg)
                except Exception:
                    pass

        for w in clickable:
            w.bind("<Button-1>", lambda _e=None, item=ev: self._open_calendar_event(item))
            w.bind("<Enter>", lambda _e=None: _set_bg(hover_bg), add="+")
            w.bind("<Leave>", lambda _e=None: _set_bg(normal_bg), add="+")

    # ==========================================================================
    # ABERTURA DE DETALHES (NOTA, AGENDAMENTO, TAREFA E DIA CHEIO)
    # ==========================================================================

    def _open_calendar_event(self, ev: CalendarEvent):
        """Abre a janela apropriada ao clicar em uma Nota, Agendamento ou Tarefa."""
        if ev is None:
            return
        source = getattr(ev, "source", "")
        ev_type = getattr(ev, "event_type", "")

        if source == "diary" or ev_type == "note":
            self._open_date(ev.date_iso)
            return

        if source in ("task", "task_reminder"):
            task_id = getattr(ev, "item_id", None)
            if task_id is not None:
                self._open_task_detail(task_id)
            return

        if source == "schedule":
            sched_id = getattr(ev, "item_id", None)
            if sched_id is not None:
                self._open_schedule_detail(sched_id)
            return

    def _open_date(self, date_iso: str):
        """Abre a anotação da data selecionada em uma janela dedicada de leitura/edição."""
        if self._reader_dialog is not None:
            try:
                if self._reader_dialog.winfo_exists():
                    if not self._reader_dialog._confirm_can_close():
                        return
                    self._reader_dialog.destroy()
            except Exception:
                pass
            self._reader_dialog = None

        author_str = (
            f"{self.current_user.full_name} (@{self.current_user.username})"
            if self.current_user
            else None
        )
        self._reader_dialog = DiaryNoteReaderDialog(
            parent=self,
            diary_service=self.diary_service,
            user_id=self.current_user.id,
            date_iso=date_iso,
            author_label=author_str,
            on_entry_saved=self._on_calendar_data_mutated,
            on_open_in_diary=self.on_open_diary_date,
        )
        return self._reader_dialog

    def _open_task_detail(self, task_id: int):
        """Abre a janela completa de detalhes, histórico e andamento da tarefa/agendamento."""
        if self._task_detail_dialog is not None:
            try:
                if self._task_detail_dialog.winfo_exists():
                    self._task_detail_dialog.destroy()
            except Exception:
                pass
            self._task_detail_dialog = None

        self._task_detail_dialog = TaskDetailDialog(
            parent=self,
            task_service=self.task_service,
            user_id=self.current_user.id,
            task_id=task_id,
            on_task_changed=self._on_calendar_data_mutated,
            on_open_diary_date=self.on_open_diary_date,
        )
        return self._task_detail_dialog

    def _open_schedule_detail(self, schedule_id: int):
        """Abre a janela de detalhes de um agendamento da tabela `schedules`."""
        if self._schedule_detail_dialog is not None:
            try:
                if self._schedule_detail_dialog.winfo_exists():
                    self._schedule_detail_dialog.destroy()
            except Exception:
                pass
            self._schedule_detail_dialog = None

        self._schedule_detail_dialog = ScheduleDetailDialog(
            parent=self,
            schedule_service=self.schedule_service,
            user_id=self.current_user.id,
            schedule_id=schedule_id,
            on_schedule_changed=self._on_calendar_data_mutated,
        )
        return self._schedule_detail_dialog

    def _open_day_events_dialog(self, date_iso: str):
        """Abre a janela completa listando todos os registros da data clicada (via '+N mais')."""
        if self._day_events_dialog is not None:
            try:
                if self._day_events_dialog.winfo_exists():
                    self._day_events_dialog.destroy()
            except Exception:
                pass
            self._day_events_dialog = None

        self._day_events_dialog = DayEventsDialog(
            parent=self,
            date_iso=date_iso,
            events_loader=lambda d: self.calendar_service.get_events_for_date(
                user_id=self.current_user.id,
                date_iso=d,
                event_filter=self.event_filter,
            ),
            on_open_event=self._open_calendar_event,
            on_new_task=lambda d: self._handle_new_task_for_date(d),
            on_open_note=self._open_date,
        )
        return self._day_events_dialog

    def _on_open_current_selected(self):
        self._open_date(self.selected_date_iso)

    def _handle_new_task_for_selected_day(self):
        self._handle_new_task_for_date(self.selected_date_iso)

    def _handle_new_task_for_date(self, date_iso: str):
        """Abre o formulário de nova tarefa/agendamento pré-preenchido com a data do calendário."""
        cats = self.task_service.list_categories(self.current_user.id)
        dlg = TaskFormDialog(
            self,
            title_window="Nova Tarefa / Agendamento",
            categories=cats,
            initial_due_date=date_iso,
        )
        if dlg.result is None:
            return
        new_task, msg = self.task_service.create_task(
            user_id=self.current_user.id,
            **dlg.result,
        )
        if new_task is None:
            show_message(self, "Erro ao Salvar", msg, kind="danger")
            return
        self._on_calendar_data_mutated()

    # ==========================================================================
    # INTEGRAÇÃO COMPLETA E IMEDIATA COM OS TEMAS
    # ==========================================================================

    def refresh_theme(self):
        """
        Reaplica imediatamente todas as cores, bordas, textos, fontes e estados visuais
        da tela de Calendário, do CalendarWidget e de quaisquer janelas de detalhes abertas.
        """
        if not self.winfo_exists():
            return

        self._palette = build_calendar_palette()
        pal = self._palette

        try:
            self.header_card.configure(
                fg_color=config.COLORS["card_dark"],
                border_color=config.COLORS["border_dark"],
            )
            self.lbl_title.configure(
                text_color=config.COLORS["text_dark"],
                font=get_ui_font(size_delta=5, weight="bold"),
            )
            self.lbl_month_summary.configure(
                text_color=config.COLORS["text_muted"],
                font=get_ui_font(size_delta=-1),
            )
            self._style_filter_buttons()

            self.right_col.configure(
                fg_color=config.COLORS["card_dark"],
                border_color=config.COLORS["border_dark"],
            )
            self.lbl_month_entries.configure(
                text_color=config.COLORS["text_dark"],
                font=get_ui_font(size_delta=2, weight="bold"),
            )
            self.btn_show_all_month.configure(
                fg_color=pal["nav_btn_bg"],
                hover_color=pal["nav_btn_hover"],
                text_color=pal["nav_btn_fg"],
                font=get_ui_font(size_delta=-2, weight="bold"),
            )
            self.day_actions_bar.configure(
                fg_color=pal["legend_bg"],
                border_color=pal["cell_border"],
            )
            self.btn_open_selected.configure(
                fg_color=pal["note_accent"],
                hover_color=pal["note_btn_hover"],
                text_color=pal["note_badge_fg"],
                font=get_ui_font(size_delta=-1, weight="bold"),
            )
            self.btn_new_task_day.configure(
                fg_color=pal["today_btn_bg"],
                hover_color=pal["today_btn_hover"],
                text_color=pal["today_btn_fg"],
                font=get_ui_font(size_delta=-1, weight="bold"),
            )
        except Exception:
            pass

        # Atualiza o componente do calendário
        if hasattr(self, "calendar_widget") and self.calendar_widget.winfo_exists():
            self.calendar_widget.refresh_theme()

        # Re-renderiza o painel direito com as cores atualizadas do tema
        if self._showing_single_day:
            self._render_selected_day_panel(self.selected_date_iso)
        else:
            self._render_month_entries(self.current_year, self.current_month)

        if self._preview_image_manager is not None:
            try:
                self._preview_image_manager.apply_theme()
            except Exception:
                pass

        # Propaga o tema imediatamente para janelas de detalhes abertas a partir do calendário
        for dlg_attr in (
            "_reader_dialog",
            "_task_detail_dialog",
            "_schedule_detail_dialog",
            "_day_events_dialog",
        ):
            dlg = getattr(self, dlg_attr, None)
            if dlg is not None:
                try:
                    if dlg.winfo_exists() and hasattr(dlg, "refresh_theme"):
                        dlg.refresh_theme()
                except Exception:
                    pass

        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass
