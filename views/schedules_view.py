"""
Tela principal do Gerenciador de Tarefas e Agendamentos (evolução do menu Agendamentos).
Experiência estilo Microsoft To Do integrada ao Anotações Inteligente:
- Indicadores de produtividade (Pendentes, Em andamento, Concluídas, Atrasadas, Para hoje)
- 8 abas/visões rápidas + pesquisa em título/descrição/histórico + filtros + ordenação
- Listagem moderna com alteração rápida de status e destaque visual para tarefas do dia/atrasadas
- Painel lateral completo de Detalhes da Tarefa (Informações gerais, Ações e Andamento/Histórico cronológico).
"""

import datetime
import tkinter as tk
from typing import Any, Callable, Dict, List, Optional, Tuple
import customtkinter as ctk

import config
from database.connection import get_data_fingerprint
from models.user import User
from models.task import (
    PRIORITY_LABELS,
    STATUS_LABELS,
    Task,
    normalize_status,
)
from services.schedule_service import ScheduleService
from services.task_service import TaskService
from utils.date_utils import parse_date_input
from utils.input_masks import (
    DATE_MASK_PLACEHOLDER,
    attach_date_mask,
    validate_br_date_strict,
)
from utils.notification_utils import send_windows_notification
from views.components.dialogs import ask_confirmation, show_message
from views.components.task_dialogs import (
    TaskDetailDialog,
    TaskFormDialog,
    TaskHistoryDialog,
    TASK_PRIORITY_COLORS,
    TASK_PRIORITY_ICONS,
    TASK_STATUS_COLORS,
    TASK_STATUS_ICONS,
)


PRIORITY_COLORS = TASK_PRIORITY_COLORS
PRIORITY_ICONS = TASK_PRIORITY_ICONS
STATUS_COLORS = TASK_STATUS_COLORS
STATUS_ICONS = TASK_STATUS_ICONS

TAB_DEFINITIONS = [
    ("todas", "Todas"),
    ("pendentes", "Pendentes"),
    ("em_andamento", "Em andamento"),
    ("concluidas", "Concluídas"),
    ("canceladas", "Canceladas"),
    ("atrasadas", "Atrasadas"),
    ("hoje", "☀️ Para hoje"),
    ("proximos_dias", "Próximos dias"),
]

SORT_OPTIONS = {
    "Data prevista": "due_date",
    "Prioridade": "priority",
    "Data de cadastro": "created_at",
    "Última atualização": "updated_at",
}


class SchedulesView(ctk.CTkFrame):
    """
    Tela do Gerenciador de Tarefas e Agendamentos.
    Mantém o nome `SchedulesView` e assinatura compatível com `MainWindow`.
    """

    def __init__(
        self,
        master,
        current_user: User,
        schedule_service: Optional[ScheduleService] = None,
        on_open_diary_date: Optional[Callable[[str, int], None]] = None,
        task_service: Optional[TaskService] = None,
    ):
        super().__init__(master, fg_color="transparent")
        self.current_user = current_user
        self.schedule_service = schedule_service
        self.on_open_diary_date = on_open_diary_date

        db_path = (
            task_service.db_path
            if task_service is not None
            else (schedule_service.db_path if schedule_service is not None else config.DB_PATH)
        )
        self.task_service = task_service or TaskService(db_path=db_path)

        # Estado de filtros, ordenação e seleção
        self.current_tab: str = "todas"
        self.current_sort_by: str = "due_date"
        self.current_sort_desc: bool = False
        self.selected_task_id: Optional[int] = None
        self.history_descending: bool = False
        self._tasks_cache: List[Task] = []
        self._card_frames: Dict[int, Any] = {}
        self._card_last_note_labels: Dict[int, Any] = {}
        self._card_history_buttons: Dict[int, Any] = {}
        self._wrap_labels: List[Tuple[Any, int]] = []
        self._last_list_width: int = 0
        self._wrap_resize_job: Optional[str] = None
        self._render_token: int = 0
        self._render_job_id: Optional[str] = None
        self._last_data_fingerprint: Optional[Tuple[Any, ...]] = None
        self._detail_dialog: Optional[TaskDetailDialog] = None
        self._history_dialog: Optional[TaskHistoryDialog] = None
        self._tab_buttons: Dict[str, ctk.CTkButton] = {}
        self._summary_labels: Dict[str, ctk.CTkLabel] = {}
        self._search_after_id: Optional[str] = None

        self._status_label_to_key = {v: k for k, v in STATUS_LABELS.items()}
        self._prio_label_to_key = {v: k for k, v in PRIORITY_LABELS.items()}

        self._build_ui()
        self.refresh()

    def pause_background_tasks(self):
        """Cancela jobs pendentes de busca/renderização ao ocultar a tela em cache."""
        self._render_token += 1
        for attr in ("_search_after_id", "_wrap_resize_job", "_render_job_id"):
            tid = getattr(self, attr, None)
            if tid is not None:
                try:
                    self.after_cancel(tid)
                except Exception:
                    pass
                setattr(self, attr, None)

    def _compute_data_fingerprint(self) -> Tuple[Any, ...]:
        return get_data_fingerprint(
            self.task_service.db_path,
            self.current_user.id,
            ("tarefas", "historico_tarefas", "lembretes_tarefas"),
        )

    def on_view_activated(self, **_kwargs):
        """Só recarrega a lista ao reabrir em cache se alguma tarefa/histórico/lembrete mudou."""
        if not self.winfo_exists():
            return
        curr_fp = self._compute_data_fingerprint()
        if curr_fp != self._last_data_fingerprint:
            self.refresh()

    def refresh_theme(self):
        if self.winfo_exists():
            self.refresh()

    def destroy(self):
        self.pause_background_tasks()
        for dlg_attr in ("_detail_dialog", "_history_dialog"):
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
        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=0)  # Cabeçalho
        self.grid_rowconfigure(1, weight=0)  # Cards de indicadores
        self.grid_rowconfigure(2, weight=0)  # Abas + pesquisa/filtros
        self.grid_rowconfigure(3, weight=1)  # Grid completo de tarefas (largura total)

        # --- ROW 0: CABEÇALHO ---
        header = ctk.CTkFrame(self, fg_color="transparent")
        header.grid(row=0, column=0, sticky="ew", padx=18, pady=(14, 8))

        title_col = ctk.CTkFrame(header, fg_color="transparent")
        title_col.pack(side="left", fill="x", expand=True)

        ctk.CTkLabel(
            title_col,
            text="✅ Agendamentos & Tarefas",
            font=ctk.CTkFont(size=21, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(anchor="w")

        ctk.CTkLabel(
            title_col,
            text="Organize suas atividades, acompanhe o andamento passo a passo e receba lembretes no Windows.",
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        ).pack(anchor="w", pady=(1, 0))

        actions_hdr = ctk.CTkFrame(header, fg_color="transparent")
        actions_hdr.pack(side="right")

        ctk.CTkButton(
            actions_hdr,
            text="🔔 Testar Aviso",
            width=124,
            height=36,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark"],
            hover_color=config.COLORS["card_dark_alt"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self._handle_test_notification,
        ).pack(side="left", padx=(0, 8))

        ctk.CTkButton(
            actions_hdr,
            text="➕ Nova Tarefa",
            width=142,
            height=36,
            corner_radius=8,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._handle_new_task,
        ).pack(side="left")

        # --- ROW 1: INDICADORES DE PRODUTIVIDADE ---
        cards_row = ctk.CTkFrame(self, fg_color="transparent")
        cards_row.grid(row=1, column=0, sticky="ew", padx=18, pady=(0, 8))
        for i in range(5):
            cards_row.grid_columnconfigure(i, weight=1, uniform="kpi")

        kpis = [
            ("pendentes", "📋 Pendentes", ("#2563EB", "#3B82F6")),
            ("em_andamento", "🚀 Em andamento", ("#7C3AED", "#8B5CF6")),
            ("concluidas", "✅ Concluídas", ("#059669", "#10B981")),
            ("atrasadas", "🚨 Atrasadas", ("#DC2626", "#EF4444")),
            ("hoje", "☀️ Para hoje", ("#D97706", "#F59E0B")),
        ]
        for idx, (key, label, accent) in enumerate(kpis):
            pad_l = 0 if idx == 0 else 4
            pad_r = 0 if idx == len(kpis) - 1 else 4
            card = ctk.CTkFrame(
                cards_row,
                corner_radius=10,
                fg_color=config.COLORS["card_dark"],
                border_width=1,
                border_color=config.COLORS["border_dark"],
                cursor="hand2",
            )
            card.grid(row=0, column=idx, sticky="ew", padx=(pad_l, pad_r))

            inner = ctk.CTkFrame(card, fg_color="transparent")
            inner.pack(fill="x", padx=12, pady=8)

            lbl_val = ctk.CTkLabel(
                inner,
                text="0",
                font=ctk.CTkFont(size=20, weight="bold"),
                text_color=accent,
                anchor="w",
            )
            lbl_val.pack(side="left", padx=(0, 8))

            lbl_name = ctk.CTkLabel(
                inner,
                text=label,
                font=ctk.CTkFont(size=12, weight="bold"),
                text_color=config.COLORS["text_dark"],
                anchor="w",
            )
            lbl_name.pack(side="left", fill="x", expand=True)

            self._summary_labels[key] = lbl_val
            for w in (card, inner, lbl_val, lbl_name):
                w.bind("<Button-1>", lambda _e, k=key: self._set_tab(k))

        # --- ROW 2: ABAS + PESQUISA, FILTROS E ORDENAÇÃO ---
        controls_card = ctk.CTkFrame(
            self,
            corner_radius=10,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        controls_card.grid(row=2, column=0, sticky="ew", padx=18, pady=(0, 8))

        # 2.1 Abas de visualização
        tabs_row = ctk.CTkFrame(controls_card, fg_color="transparent")
        tabs_row.pack(fill="x", padx=10, pady=(8, 6))

        for tab_key, tab_title in TAB_DEFINITIONS:
            btn = ctk.CTkButton(
                tabs_row,
                text=tab_title,
                height=30,
                width=74,
                corner_radius=7,
                font=ctk.CTkFont(size=11, weight="bold"),
                fg_color="transparent",
                hover_color=config.COLORS["card_dark_alt"],
                text_color=config.COLORS["text_dark"],
                command=lambda k=tab_key: self._set_tab(k),
            )
            btn.pack(side="left", padx=(0, 4))
            self._tab_buttons[tab_key] = btn

        # 2.2 Pesquisa + Filtros + Ordenação
        filters_row = ctk.CTkFrame(controls_card, fg_color="transparent")
        filters_row.pack(fill="x", padx=10, pady=(0, 8))

        self.entry_search = ctk.CTkEntry(
            filters_row,
            height=32,
            placeholder_text="🔍 Pesquisar por título, descrição ou andamento...",
            corner_radius=7,
        )
        self.entry_search.pack(side="left", fill="x", expand=True, padx=(0, 6))
        self.entry_search.bind("<KeyRelease>", self._on_search_key_release)
        self.entry_search.bind("<Return>", lambda _e: self.refresh())

        self.opt_filter_priority = ctk.CTkOptionMenu(
            filters_row,
            values=["Prioridade: Todas"] + list(PRIORITY_LABELS.values()),
            width=136,
            height=32,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
            command=lambda _v: self.refresh(),
        )
        self.opt_filter_priority.set("Prioridade: Todas")
        self.opt_filter_priority.pack(side="left", padx=(0, 5))

        self.opt_filter_status = ctk.CTkOptionMenu(
            filters_row,
            values=["Status: Todos"] + list(STATUS_LABELS.values()),
            width=128,
            height=32,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
            command=lambda _v: self.refresh(),
        )
        self.opt_filter_status.set("Status: Todos")
        self.opt_filter_status.pack(side="left", padx=(0, 5))

        ctk.CTkLabel(
            filters_row,
            text="De:",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_muted"],
        ).pack(side="left", padx=(2, 3))

        self.entry_date_from = ctk.CTkEntry(
            filters_row,
            width=102,
            height=32,
            placeholder_text=DATE_MASK_PLACEHOLDER,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
        )
        self.entry_date_from.pack(side="left", padx=(0, 5))
        attach_date_mask(self.entry_date_from, allow_empty=True)
        self.entry_date_from.bind("<Return>", lambda _e: self._on_date_filter_commit(show_error=True))
        self.entry_date_from.bind("<FocusOut>", lambda _e: self._on_date_filter_commit(show_error=False))

        ctk.CTkLabel(
            filters_row,
            text="Até:",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_muted"],
        ).pack(side="left", padx=(0, 3))

        self.entry_date_to = ctk.CTkEntry(
            filters_row,
            width=102,
            height=32,
            placeholder_text=DATE_MASK_PLACEHOLDER,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
        )
        self.entry_date_to.pack(side="left", padx=(0, 5))
        attach_date_mask(self.entry_date_to, allow_empty=True)
        self.entry_date_to.bind("<Return>", lambda _e: self._on_date_filter_commit(show_error=True))
        self.entry_date_to.bind("<FocusOut>", lambda _e: self._on_date_filter_commit(show_error=False))

        self.opt_sort_by = ctk.CTkOptionMenu(
            filters_row,
            values=list(SORT_OPTIONS.keys()),
            width=134,
            height=32,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
            command=self._on_sort_changed,
        )
        self.opt_sort_by.set("Data prevista")
        self.opt_sort_by.pack(side="left", padx=(0, 4))

        self.btn_sort_dir = ctk.CTkButton(
            filters_row,
            text="↑",
            width=30,
            height=32,
            corner_radius=7,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._toggle_sort_direction,
        )
        self.btn_sort_dir.pack(side="left", padx=(0, 4))

        ctk.CTkButton(
            filters_row,
            text="Limpar",
            width=60,
            height=32,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["text_muted"],
            command=self._clear_filters,
        ).pack(side="left")

        # --- ROW 3: GRID PRINCIPAL DE TAREFAS (100% DA LARGURA; DETALHES ABREM EM NOVA TELA) ---
        self.list_panel = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.list_panel.grid(row=3, column=0, sticky="nsew", padx=18, pady=(0, 14))
        self.list_panel.grid_columnconfigure(0, weight=1)
        self.list_panel.grid_rowconfigure(0, weight=0)
        self.list_panel.grid_rowconfigure(1, weight=0)
        self.list_panel.grid_rowconfigure(2, weight=1)

        list_hdr = ctk.CTkFrame(self.list_panel, fg_color="transparent")
        list_hdr.grid(row=0, column=0, sticky="ew", padx=14, pady=(10, 4))

        self.lbl_list_title = ctk.CTkLabel(
            list_hdr,
            text="📋 Todas as Tarefas",
            font=ctk.CTkFont(size=14, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_list_title.pack(side="left")

        ctk.CTkLabel(
            list_hdr,
            text="Clique em uma tarefa para abrir a tela de detalhes, histórico e edição",
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
        ).pack(side="left", padx=(12, 0))

        self.lbl_list_count = ctk.CTkLabel(
            list_hdr,
            text="0 tarefas",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_muted"],
        )
        self.lbl_list_count.pack(side="right")

        # Banner de destaque "Tarefas do Dia" (exibido dinamicamente)
        self.today_banner = ctk.CTkFrame(
            self.list_panel,
            corner_radius=8,
            fg_color=("#FEF3C7", "#2B2111"),
            border_width=1,
            border_color=("#F59E0B", "#92400E"),
        )
        self.lbl_today_banner = ctk.CTkLabel(
            self.today_banner,
            text="",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=("#92400E", "#FCD34D"),
            anchor="w",
        )
        self.lbl_today_banner.pack(side="left", padx=10, pady=6, fill="x", expand=True)

        self.btn_today_focus = ctk.CTkButton(
            self.today_banner,
            text="Ver hoje",
            width=74,
            height=24,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=("#D97706", "#B45309"),
            hover_color=("#B45309", "#D97706"),
            text_color="#FFFFFF",
            command=lambda: self._set_tab("hoje"),
        )
        self.btn_today_focus.pack(side="right", padx=8, pady=5)

        self.list_scroll = ctk.CTkScrollableFrame(
            self.list_panel,
            fg_color="transparent",
            corner_radius=0,
        )
        self.list_scroll.grid(row=2, column=0, sticky="nsew", padx=8, pady=(4, 10))
        self.list_scroll.bind("<Configure>", self._on_list_configure, add="+")

    # ==========================================================================
    # FILTROS, ABAS E ORDENAÇÃO
    # ==========================================================================

    def _set_tab(self, tab_key: str):
        self.current_tab = tab_key
        self.refresh()

    def _on_search_key_release(self, _event=None):
        if self._search_after_id is not None:
            try:
                self.after_cancel(self._search_after_id)
            except Exception:
                pass
        self._search_after_id = self.after(180, self.refresh)

    def _on_sort_changed(self, selected_label: str):
        self.current_sort_by = SORT_OPTIONS.get(selected_label, "due_date")
        if self.current_sort_by in ("created_at", "updated_at"):
            self.current_sort_desc = True
        else:
            self.current_sort_desc = False
        self.btn_sort_dir.configure(text="↓" if self.current_sort_desc else "↑")
        self.refresh()

    def _toggle_sort_direction(self):
        self.current_sort_desc = not self.current_sort_desc
        self.btn_sort_dir.configure(text="↓" if self.current_sort_desc else "↑")
        self.refresh()

    def _on_date_filter_commit(self, show_error: bool = False):
        ok_from, iso_from, err_from = validate_br_date_strict(
            self.entry_date_from.get(), allow_empty=True, field_name="Data inicial do filtro"
        )
        if hasattr(self.entry_date_from, "_input_mask"):
            self.entry_date_from._input_mask.set_error_state(not ok_from)
        if not ok_from:
            if show_error:
                show_message(self, "Data Inválida", err_from, kind="warning")
                self.entry_date_from.focus_set()
            return

        ok_to, iso_to, err_to = validate_br_date_strict(
            self.entry_date_to.get(), allow_empty=True, field_name="Data final do filtro"
        )
        if hasattr(self.entry_date_to, "_input_mask"):
            self.entry_date_to._input_mask.set_error_state(not ok_to)
        if not ok_to:
            if show_error:
                show_message(self, "Data Inválida", err_to, kind="warning")
                self.entry_date_to.focus_set()
            return

        if iso_from and iso_to and iso_from > iso_to:
            if hasattr(self.entry_date_to, "_input_mask"):
                self.entry_date_to._input_mask.set_error_state(True)
            if show_error:
                show_message(
                    self,
                    "Período Inválido",
                    "A data inicial do filtro não pode ser posterior à data final.",
                    kind="warning",
                )
                self.entry_date_to.focus_set()
            return

        self.refresh()

    def _clear_filters(self):
        self.current_tab = "todas"
        self.entry_search.delete(0, "end")
        self.opt_filter_priority.set("Prioridade: Todas")
        self.opt_filter_status.set("Status: Todos")
        self.entry_date_from.delete(0, "end")
        self.entry_date_to.delete(0, "end")
        for ent in (self.entry_date_from, self.entry_date_to):
            if hasattr(ent, "_input_mask"):
                ent._input_mask.set_error_state(False)
        self.opt_sort_by.set("Data prevista")
        self.current_sort_by = "due_date"
        self.current_sort_desc = False
        self.btn_sort_dir.configure(text="↑")
        self.refresh()

    def _update_tab_styles(self, counts: Dict[str, int]):
        count_map = {
            "todas": counts["total"],
            "pendentes": counts["pendentes"],
            "em_andamento": counts["em_andamento"],
            "concluidas": counts["concluidas"],
            "canceladas": counts["canceladas"],
            "atrasadas": counts["atrasadas"],
            "hoje": counts["hoje"],
            "proximos_dias": counts["proximos_dias"],
        }
        for key, base_title in TAB_DEFINITIONS:
            btn = self._tab_buttons.get(key)
            if not btn:
                continue
            cnt = count_map.get(key, 0)
            btn.configure(text=f"{base_title} ({cnt})")
            if key == self.current_tab:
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

    def _get_active_filters(self) -> Dict[str, str]:
        prio_val = self.opt_filter_priority.get()
        prio_filter = "" if prio_val.startswith("Prioridade:") else self._prio_label_to_key.get(prio_val, "")

        status_val = self.opt_filter_status.get()
        status_filter = "" if status_val.startswith("Status:") else self._status_label_to_key.get(status_val, "")

        ok_from, date_from, _ = validate_br_date_strict(self.entry_date_from.get(), allow_empty=True)
        if not ok_from:
            date_from = ""

        ok_to, date_to, _ = validate_br_date_strict(self.entry_date_to.get(), allow_empty=True)
        if not ok_to:
            date_to = ""

        return {
            "search_query": self.entry_search.get().strip(),
            "priority_filter": prio_filter,
            "status_filter": status_filter,
            "date_from": date_from,
            "date_to": date_to,
        }

    # ==========================================================================
    # ATUALIZAÇÃO DA TELA E RENDERIZAÇÃO DA LISTAGEM
    # ==========================================================================

    def refresh(self):
        """Recarrega indicadores, listagem filtrada e painel de detalhes (com renderização leve/progressiva)."""
        if not self.winfo_exists():
            return

        self._render_token += 1
        if self._render_job_id is not None:
            try:
                self.after_cancel(self._render_job_id)
            except Exception:
                pass
            self._render_job_id = None

        self._last_data_fingerprint = self._compute_data_fingerprint()
        counts = self.task_service.get_summary_counts(self.current_user.id)
        for key, lbl in self._summary_labels.items():
            lbl.configure(text=str(counts.get(key, 0)))

        self._update_tab_styles(counts)

        # Banner de destaque "Para hoje"
        today_count = counts.get("hoje", 0)
        if today_count > 0 and self.current_tab != "hoje":
            plural = "tarefa prevista" if today_count == 1 else "tarefas previstas"
            self.lbl_today_banner.configure(
                text=f"☀️ Foco do Dia: você tem {today_count} {plural} para hoje!"
            )
            self.today_banner.grid(row=1, column=0, sticky="ew", padx=12, pady=(2, 4))
        else:
            self.today_banner.grid_forget()

        # Título contextual da listagem
        tab_title_map = {
            "todas": "📋 Todas as Tarefas",
            "pendentes": "⏳ Minhas Tarefas Pendentes",
            "em_andamento": "🚀 Tarefas em Andamento",
            "concluidas": "✅ Tarefas Concluídas",
            "canceladas": "🚫 Tarefas Canceladas",
            "atrasadas": "🚨 Tarefas Atrasadas",
            "hoje": "☀️ Foco de Hoje — Tarefas do Dia",
            "proximos_dias": "🗓️ Próximos Dias",
        }
        self.lbl_list_title.configure(text=tab_title_map.get(self.current_tab, "📋 Tarefas"))

        flt = self._get_active_filters()
        tasks = self.task_service.list_tasks(
            user_id=self.current_user.id,
            tab=self.current_tab,
            search_query=flt["search_query"],
            status_filter=flt["status_filter"] or None,
            priority_filter=flt["priority_filter"] or None,
            date_from=flt["date_from"],
            date_to=flt["date_to"],
            sort_by=self.current_sort_by,
            sort_desc=self.current_sort_desc,
        )
        self._tasks_cache = tasks
        self.lbl_list_count.configure(
            text=f"{len(tasks)} {'tarefa' if len(tasks) == 1 else 'tarefas'}"
        )

        # Renderiza grid adaptativo de cards
        for child in self.list_scroll.winfo_children():
            child.destroy()
        self._card_frames.clear()
        self._card_last_note_labels.clear()
        self._card_history_buttons.clear()
        self._wrap_labels.clear()

        if not tasks:
            self._render_empty_list_state()
        else:
            # Renderiza os primeiros cards imediatamente (área visível); continua em lotes sem travar a UI
            initial_sync = 6
            token = self._render_token
            for task in tasks[:initial_sync]:
                self._render_task_card(task)

            if len(tasks) > initial_sync:
                def _render_next_batch(start_idx: int):
                    self._render_job_id = None
                    if token != self._render_token or not self.winfo_exists():
                        return
                    end_idx = min(len(tasks), start_idx + 6)
                    for t in tasks[start_idx:end_idx]:
                        self._render_task_card(t)
                    if end_idx < len(tasks):
                        self._render_job_id = self.after(12, lambda: _render_next_batch(end_idx))
                    else:
                        self._highlight_selected_card()
                        self.after_idle(self._update_card_wraplengths)

                self._render_job_id = self.after(15, lambda: _render_next_batch(initial_sync))

        # Mantém referência visual da tarefa selecionada se ainda existir
        if self.selected_task_id is not None:
            task_ids_set = {t.id for t in tasks}
            if self.selected_task_id not in task_ids_set:
                still_exists = self.task_service.get_task_by_id(
                    self.selected_task_id, self.current_user.id, include_details=False
                )
                if still_exists is None:
                    self.selected_task_id = tasks[0].id if tasks else None
        elif tasks:
            self.selected_task_id = tasks[0].id

        self._highlight_selected_card()
        self.after_idle(self._update_card_wraplengths)

    def _on_list_configure(self, event):
        w = getattr(event, "width", 0)
        if w > 120 and abs(w - self._last_list_width) >= 12:
            self._last_list_width = w
            if self._wrap_resize_job is not None:
                try:
                    self.after_cancel(self._wrap_resize_job)
                except Exception:
                    pass
            try:
                if self.winfo_exists():
                    self._wrap_resize_job = self.after(40, self._update_card_wraplengths)
            except Exception:
                self._wrap_resize_job = None

    def _current_wrap_width(self, reserved_px: int) -> int:
        try:
            avail = self.list_scroll.winfo_width()
        except Exception:
            avail = 0
        if avail < 260:
            avail = self._last_list_width or 880
        return max(260, avail - reserved_px)

    def _update_card_wraplengths(self):
        self._wrap_resize_job = None
        if not self.winfo_exists():
            return
        for lbl, reserved in list(self._wrap_labels):
            try:
                if lbl.winfo_exists():
                    lbl.configure(wraplength=self._current_wrap_width(reserved))
            except Exception:
                pass

    def _render_empty_list_state(self):
        box = ctk.CTkFrame(
            self.list_scroll,
            corner_radius=10,
            fg_color=config.COLORS["card_dark_alt"],
        )
        box.pack(fill="x", padx=6, pady=24)

        ctk.CTkLabel(
            box,
            text="✨ Nenhuma tarefa encontrada nesta visualização",
            font=ctk.CTkFont(size=14, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(pady=(22, 4))

        ctk.CTkLabel(
            box,
            text="Crie uma nova tarefa ou ajuste os filtros/abas acima.",
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
        ).pack(pady=(0, 14))

        ctk.CTkButton(
            box,
            text="➕ Cadastrar Nova Tarefa",
            height=34,
            corner_radius=8,
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._handle_new_task,
        ).pack(pady=(0, 20))

    def _get_task_accent_color(self, task: Task):
        if task.is_overdue():
            return ("#DC2626", "#EF4444")
        if task.status == "concluida":
            return ("#059669", "#10B981")
        if task.status == "cancelada":
            return ("#64748B", "#64748B")
        if task.priority == "urgente":
            return ("#DC2626", "#EF4444")
        if task.status == "em_andamento":
            return ("#7C3AED", "#8B5CF6")
        if task.is_due_today():
            return ("#D97706", "#F59E0B")
        return PRIORITY_COLORS.get(task.priority, ("#2563EB", "#3B82F6"))

    @staticmethod
    def _res_col(token, is_dark: bool) -> str:
        if isinstance(token, (tuple, list)):
            return str(token[1 if is_dark else 0])
        return str(token)

    def _render_task_card(self, task: Task):
        from utils.theme_manager import get_active_visual_settings

        is_dark = ctk.get_appearance_mode() == "Dark"
        fam = str(get_active_visual_settings().get("fonte_geral") or "Segoe UI")

        card_bg = self._res_col(config.COLORS["card_dark_alt"], is_dark)
        inner_bg = self._res_col(config.COLORS["card_dark"], is_dark)
        border_col = self._res_col(config.COLORS["border_dark"], is_dark)
        primary_col = self._res_col(config.COLORS["primary"], is_dark)
        text_col = self._res_col(config.COLORS["text_dark"], is_dark)
        muted_col = self._res_col(config.COLORS["text_muted"], is_dark)
        btn_fg = self._res_col(config.COLORS["button_text"], is_dark)

        accent = self._res_col(self._get_task_accent_color(task), is_dark)
        is_selected = task.id == self.selected_task_id
        overdue = task.is_overdue()
        due_today = task.is_due_today()

        card = tk.Frame(
            self.list_scroll,
            bg=card_bg,
            bd=0,
            highlightthickness=2 if is_selected else 1,
            highlightbackground=primary_col if is_selected else border_col,
            highlightcolor=primary_col if is_selected else border_col,
            cursor="hand2",
        )
        card.pack(fill="x", padx=4, pady=5)
        self._card_frames[task.id] = card

        # Faixa lateral colorida de indicador visual
        bar = tk.Frame(card, width=5, bg=accent, bd=0, highlightthickness=0, cursor="hand2")
        bar.pack(side="left", fill="y", padx=(7, 10), pady=10)

        body = tk.Frame(card, bg=card_bg, bd=0, highlightthickness=0, cursor="hand2")
        body.pack(side="left", fill="both", expand=True, padx=(0, 12), pady=10)

        # --- Linha 1: Concluir rápido + Título completo adaptativo + Ações rápidas ---
        top_row = tk.Frame(body, bg=card_bg, bd=0, highlightthickness=0, cursor="hand2")
        top_row.pack(fill="x")

        toggle_icon = "✓" if task.is_completed else "○"
        green_hex = "#10B981" if is_dark else "#059669"
        toggle_bg = green_hex if task.is_completed else inner_bg
        toggle_fg = "#FFFFFF" if task.is_completed else muted_col
        btn_check = tk.Button(
            top_row,
            text=toggle_icon,
            width=2,
            bg=toggle_bg,
            fg=toggle_fg,
            activebackground=green_hex,
            activeforeground="#FFFFFF",
            font=(fam, 10, "bold"),
            relief="flat",
            bd=0,
            highlightthickness=1,
            highlightbackground=green_hex if task.is_completed else border_col,
            cursor="hand2",
            command=lambda t=task: self._handle_quick_toggle_complete(t),
        )
        btn_check.pack(side="left", padx=(0, 8), anchor="n")

        title_font = (
            (fam, 11, "bold overstrike")
            if (task.is_completed or task.is_canceled)
            else (fam, 11, "bold")
        )
        title_color = muted_col if (task.is_completed or task.is_canceled) else text_col
        lbl_title = tk.Label(
            top_row,
            text=task.title,
            bg=card_bg,
            fg=title_color,
            font=title_font,
            anchor="w",
            justify="left",
            wraplength=self._current_wrap_width(420),
            cursor="hand2",
        )
        lbl_title.pack(side="left", fill="x", expand=True, padx=(0, 10))
        self._wrap_labels.append((lbl_title, 420))

        right_controls = tk.Frame(top_row, bg=card_bg, bd=0, highlightthickness=0)
        right_controls.pack(side="right", anchor="n")

        # Botão dedicado para visualizar o Histórico completo (somente leitura)
        btn_history = tk.Button(
            right_controls,
            text="📜 Histórico",
            bg=inner_bg,
            fg=btn_fg,
            activebackground=primary_col,
            activeforeground="#FFFFFF",
            font=(fam, 9, "bold"),
            relief="flat",
            bd=0,
            padx=9,
            pady=4,
            cursor="hand2",
            command=lambda tid=task.id: self.open_task_history(tid),
        )
        btn_history.pack(side="left", padx=(0, 6))
        self._card_history_buttons[task.id] = btn_history

        # Seletor rápido de Status diretamente no grid
        opt_card_status = ctk.CTkOptionMenu(
            right_controls,
            values=list(STATUS_LABELS.values()),
            width=124,
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(family=fam, size=11, weight="bold"),
            fg_color=STATUS_COLORS.get(task.status, ("#2563EB", "#3B82F6")),
            button_color=STATUS_COLORS.get(task.status, ("#2563EB", "#3B82F6")),
            button_hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=lambda val, tid=task.id: self._handle_inline_status_change(tid, val),
        )
        opt_card_status.set(task.status_label)
        opt_card_status.pack(side="left", padx=(0, 6))

        btn_details = tk.Button(
            right_controls,
            text="🔍 Detalhes",
            bg=inner_bg,
            fg=btn_fg,
            activebackground=primary_col,
            activeforeground="#FFFFFF",
            font=(fam, 9, "bold"),
            relief="flat",
            bd=0,
            padx=9,
            pady=4,
            cursor="hand2",
            command=lambda tid=task.id: self.open_task_details(tid),
        )
        btn_details.pack(side="left")

        # --- Linha 2: Badges + Data Prevista + Última Atualização ---
        badges_row = tk.Frame(body, bg=card_bg, bd=0, highlightthickness=0, cursor="hand2")
        badges_row.pack(fill="x", pady=(6, 4))

        self._make_pill(
            badges_row,
            f"{PRIORITY_ICONS.get(task.priority, '🔵')} {task.priority_label}",
            self._res_col(PRIORITY_COLORS.get(task.priority, ("#2563EB", "#3B82F6")), is_dark),
            fam=fam,
        )

        if overdue:
            self._make_pill(badges_row, "⚠️ Atrasada", "#EF4444" if is_dark else "#DC2626", fam=fam)
        elif due_today:
            self._make_pill(badges_row, "☀️ Hoje", "#F59E0B" if is_dark else "#D97706", fam=fam)

        if task.category:
            self._make_pill(badges_row, f"🏷️ {task.category}", "#475569", fam=fam)

        if task.reminder_enabled and task.active_reminders_count > 0:
            self._make_pill(badges_row, "🔔 Lembrete", "#0EA5E9" if is_dark else "#0284C7", fam=fam)

        if task.history_count > 0:
            self._make_pill(badges_row, f"💬 {task.history_count}", "#475569" if is_dark else "#64748B", fam=fam)

        due_color = ("#F87171" if is_dark else "#DC2626") if overdue else muted_col
        lbl_due = tk.Label(
            badges_row,
            text=f"📅 Previsto: {task.due_display}",
            bg=card_bg,
            fg=due_color,
            font=(fam, 9, "bold" if (overdue or due_today) else "normal"),
            anchor="w",
            cursor="hand2",
        )
        lbl_due.pack(side="left", padx=(8, 12))

        lbl_updated = tk.Label(
            badges_row,
            text=f"🕒 Atualizado: {task.last_update_br}",
            bg=card_bg,
            fg=muted_col,
            font=(fam, 9),
            anchor="e",
            cursor="hand2",
        )
        lbl_updated.pack(side="right")

        # --- Linha 3: Última anotação registrada (tamanho acompanha o conteúdo da tarefa) ---
        last_note_raw = (task.last_update_note or "").strip()
        last_box = tk.Frame(
            body,
            bg=inner_bg,
            bd=0,
            highlightthickness=1,
            highlightbackground=border_col,
            cursor="hand2",
        )
        last_box.pack(fill="x", pady=(4, 0))

        lbl_last_hdr = tk.Label(
            last_box,
            text=f"💬 Última anotação ({task.last_update_br}):" if last_note_raw else "💬 Última anotação:",
            bg=inner_bg,
            fg=muted_col,
            font=(fam, 8, "bold"),
            anchor="w",
            cursor="hand2",
        )
        lbl_last_hdr.pack(fill="x", padx=10, pady=(5, 1))

        lbl_last_body = tk.Label(
            last_box,
            text=last_note_raw if last_note_raw else "Nenhuma anotação registrada ainda.",
            bg=inner_bg,
            fg=text_col if last_note_raw else muted_col,
            font=(fam, 9, "normal" if last_note_raw else "italic"),
            anchor="w",
            justify="left",
            wraplength=self._current_wrap_width(96),
            cursor="hand2",
        )
        lbl_last_body.pack(fill="x", padx=10, pady=(0, 6))
        self._wrap_labels.append((lbl_last_body, 96))
        self._card_last_note_labels[task.id] = lbl_last_body

        # Clique em qualquer área do card abre a nova tela de detalhes da tarefa
        clickable_widgets = (
            card, bar, body, top_row, lbl_title, badges_row,
            lbl_due, lbl_updated, last_box, lbl_last_hdr, lbl_last_body,
        )
        for clickable in clickable_widgets:
            clickable.bind("<Button-1>", lambda _e=None, tid=task.id: self.open_task_details(tid))

    @staticmethod
    def _make_pill(parent, text: str, fg_color, fam: str = "Segoe UI"):
        if isinstance(fg_color, (tuple, list)):
            is_dark = ctk.get_appearance_mode() == "Dark"
            bg_hex = str(fg_color[1 if is_dark else 0])
        else:
            bg_hex = str(fg_color)
        pill = tk.Label(
            parent,
            text=text,
            font=(fam, 8, "bold"),
            bg=bg_hex,
            fg="#FFFFFF",
            padx=6,
            pady=1,
        )
        pill.pack(side="left", padx=(0, 5))
        return pill

    def _highlight_selected_card(self):
        is_dark = ctk.get_appearance_mode() == "Dark"
        primary_col = self._res_col(config.COLORS["primary"], is_dark)
        border_col = self._res_col(config.COLORS["border_dark"], is_dark)
        for tid, card in self._card_frames.items():
            if not card.winfo_exists():
                continue
            if tid == self.selected_task_id:
                card.configure(
                    highlightthickness=2,
                    highlightbackground=primary_col,
                    highlightcolor=primary_col,
                )
            else:
                card.configure(
                    highlightthickness=1,
                    highlightbackground=border_col,
                    highlightcolor=border_col,
                )

    def open_task_details(self, task_id: int) -> Optional[TaskDetailDialog]:
        """Abre a nova tela dedicada com informações somente visualização, opções de edição e histórico."""
        self.selected_task_id = task_id
        self._highlight_selected_card()

        if self._detail_dialog is not None:
            try:
                if self._detail_dialog.winfo_exists():
                    if self._detail_dialog.task_id == task_id:
                        self._detail_dialog.reload()
                        self._detail_dialog.lift()
                        self._detail_dialog.focus_force()
                        return self._detail_dialog
                    self._detail_dialog.destroy()
            except Exception:
                pass
            self._detail_dialog = None

        self._detail_dialog = TaskDetailDialog(
            parent=self,
            task_service=self.task_service,
            user_id=self.current_user.id,
            task_id=task_id,
            on_task_changed=lambda tid=task_id: self._on_task_changed_from_detail(tid),
            on_open_diary_date=self.on_open_diary_date,
            history_descending=self.history_descending,
        )
        return self._detail_dialog

    def open_task_history(self, task_id: int) -> Optional[TaskHistoryDialog]:
        """Abre a janela dedicada de visualização somente leitura do histórico cronológico da tarefa."""
        self.selected_task_id = task_id
        self._highlight_selected_card()

        if self._history_dialog is not None:
            try:
                if self._history_dialog.winfo_exists():
                    if self._history_dialog.task_id == task_id:
                        self._history_dialog.reload()
                        self._history_dialog.lift()
                        self._history_dialog.focus_force()
                        return self._history_dialog
                    self._history_dialog.destroy()
            except Exception:
                pass
            self._history_dialog = None

        self._history_dialog = TaskHistoryDialog(
            parent=self,
            task_service=self.task_service,
            user_id=self.current_user.id,
            task_id=task_id,
            history_descending=False,
        )
        return self._history_dialog

    def _on_task_changed_from_detail(self, task_id: Optional[int] = None):
        self.refresh()
        self._sync_open_history_dialog(task_id)

    def select_task(self, task_id: int):
        """Mantém compatibilidade abrindo a tela de detalhes da tarefa clicada."""
        self.open_task_details(task_id)

    def refresh_theme(self):
        """Reaplica o tema Claro/Escuro caso alguma janela de detalhes/histórico esteja aberta."""
        for dlg in (self._detail_dialog, self._history_dialog):
            if dlg is not None:
                try:
                    if dlg.winfo_exists():
                        dlg.refresh_theme()
                except Exception:
                    pass

    def _sync_open_history_dialog(self, task_id: Optional[int] = None):
        """Mantém a janela somente leitura do histórico sincronizada se a tarefa for atualizada."""
        if self._history_dialog is not None:
            try:
                if self._history_dialog.winfo_exists():
                    if task_id is None or self._history_dialog.task_id == task_id:
                        self._history_dialog.reload()
            except Exception:
                pass

    def _sync_open_detail_dialog(self, task_id: Optional[int] = None):
        """Mantém as janelas de detalhes e histórico sincronizadas se o usuário alterou o status no grid."""
        if self._detail_dialog is not None:
            try:
                if self._detail_dialog.winfo_exists():
                    if task_id is None or self._detail_dialog.task_id == task_id:
                        self._detail_dialog.reload()
            except Exception:
                pass
        self._sync_open_history_dialog(task_id)

    # ==========================================================================
    # AÇÕES DO USUÁRIO
    # ==========================================================================

    def _handle_new_task(self):
        cats = self.task_service.list_categories(self.current_user.id)
        diag = TaskFormDialog(self, "Nova Tarefa", categories=cats)
        if not diag.result:
            return
        res = diag.result
        new_task, msg = self.task_service.create_task(
            user_id=self.current_user.id,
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
        if new_task:
            self.selected_task_id = new_task.id
            self.refresh()
            show_message(self, "Sucesso", msg, kind="success")
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_edit_task(self, task: Task):
        fresh = self.task_service.get_task_by_id(task.id, self.current_user.id, include_details=True) or task
        cats = self.task_service.list_categories(self.current_user.id)
        diag = TaskFormDialog(self, f"Editar Tarefa #{fresh.id}", task=fresh, categories=cats)
        if not diag.result:
            return
        res = diag.result
        ok, msg = self.task_service.update_task(
            task_id=fresh.id,
            user_id=self.current_user.id,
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
            self.selected_task_id = fresh.id
            self.refresh()
            show_message(self, "Sucesso", msg, kind="success")
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_quick_toggle_complete(self, task: Task):
        if task.is_completed:
            ok, msg = self.task_service.reopen_task(task.id, self.current_user.id, target_status="pendente")
        else:
            ok, msg = self.task_service.complete_task(task.id, self.current_user.id)
        if ok:
            self.selected_task_id = task.id
            self.refresh()
            self._sync_open_detail_dialog(task.id)
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_inline_status_change(self, task_id: int, status_label: str):
        new_status = self._status_label_to_key.get(status_label, "pendente")
        ok, msg = self.task_service.change_status(task_id, self.current_user.id, new_status)
        if ok:
            self.selected_task_id = task_id
            self.refresh()
            self._sync_open_detail_dialog(task_id)
        else:
            show_message(self, "Erro", msg, kind="danger")

    def open_task_by_id(self, task_id: Optional[int]):
        """Abre e destaca diretamente a tarefa solicitada (ex.: ao clicar em notificação Toast)."""
        if task_id is None:
            self.refresh()
            return
        task = self.task_service.get_task_by_id(task_id, self.current_user.id, include_details=True)
        if task is None:
            task = self.task_service.get_task_by_legacy_schedule_id(task_id, self.current_user.id)
        if task is not None:
            self.current_tab = "todas"
            self.selected_task_id = task.id
            self.refresh()
            self.open_task_details(task.id)
        else:
            self.refresh()

    def open_schedule_by_id(self, schedule_id: Optional[int]):
        """Mantém compatibilidade com notificações do protocolo legado dailynotes://schedule/open."""
        self.open_task_by_id(schedule_id)

    def _handle_manual_notify(self, task: Task):
        preview = task.description[:120].replace("\n", " ") if task.description else ""
        msg = f"Prazo: {task.due_display} | Prioridade: {task.priority_label}"
        if preview:
            msg += f"\n{preview}"
        send_windows_notification(
            title=f"⏰ Tarefa - {config.APP_NAME}: {task.title}",
            message=msg,
            play_sound=True,
            task_id=task.id,
        )
        show_message(
            self,
            "Notificação Enviada",
            "A notificação vinculada à tarefa foi disparada para a Central de Ações do Windows!",
            kind="info",
        )

    def _handle_test_notification(self):
        now_time = datetime.datetime.now().strftime("%H:%M")
        send_windows_notification(
            title=f"⏰ {config.APP_NAME} - Teste de Notificação",
            message=f"As notificações do Gerenciador de Tarefas estão funcionando às {now_time}!",
            play_sound=True,
        )
        show_message(
            self,
            "Notificação de Teste",
            "Aviso disparado para a Central de Ações do Windows!",
            kind="success",
        )
