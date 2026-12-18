"""
Serviço centralizado de eventos do Calendário.
Agrega notas do diário (diaries), agendamentos (schedules + tarefas com horário/lembrete)
e tarefas (tarefas) em um modelo unificado para exibição no calendário e no painel diário/mensal,
sem duplicar registros migrados e sem alterar qualquer registro de notas.
"""

import calendar
import datetime
from dataclasses import dataclass
from typing import Any, Dict, List, Optional, Tuple

import config
from database.connection import get_connection
from models.diary import DiaryEntry
from models.schedule import Schedule
from models.task import (
    PRIORITY_LABELS,
    PRIORITY_ORDER,
    STATUS_LABELS,
    Task,
    format_iso_date_br,
    normalize_priority,
    normalize_status,
)
from services.diary_service import DiaryService
from services.image_service import extract_image_paths_from_formatting
from services.schedule_service import ScheduleService
from services.task_service import TaskService


EVENT_TYPE_LABELS: Dict[str, str] = {
    "note": "Nota",
    "schedule": "Agendamento",
    "task": "Tarefa",
}

EVENT_TYPE_ICONS: Dict[str, str] = {
    "note": "📝",
    "schedule": "⏰",
    "task": "✅",
}


@dataclass
class CalendarEvent:
    """Representa um item exibido no calendário (Nota, Agendamento ou Tarefa)."""

    event_type: str  # "note" | "schedule" | "task"
    date_iso: str  # "YYYY-MM-DD"
    title: str
    source: str  # "diary" | "schedule" | "task" | "task_reminder"
    item_id: Optional[int] = None
    time_str: str = ""
    status: str = ""
    priority: str = ""
    subtitle: str = ""
    is_overdue: bool = False
    is_completed: bool = False
    is_canceled: bool = False
    category: str = ""
    history_count: int = 0
    image_count: int = 0
    word_count: int = 0
    raw_obj: Any = None

    @property
    def icon(self) -> str:
        if self.event_type == "note":
            return "📝"
        if self.event_type == "schedule":
            if self.is_completed:
                return "✔️"
            if self.is_overdue:
                return "🚨"
            return "⏰"
        if self.is_completed:
            return "✅"
        if self.is_canceled:
            return "🚫"
        if self.is_overdue:
            return "🚨"
        if self.status == "em_andamento":
            return "🚀"
        return "☑️"

    @property
    def type_label(self) -> str:
        return EVENT_TYPE_LABELS.get(self.event_type, self.event_type)

    @property
    def status_label(self) -> str:
        if self.source == "schedule" and isinstance(self.raw_obj, Schedule):
            return self.raw_obj.status_label
        if self.status:
            return STATUS_LABELS.get(normalize_status(self.status), self.status)
        return ""

    @property
    def priority_label(self) -> str:
        if self.source == "schedule" and isinstance(self.raw_obj, Schedule):
            return self.raw_obj.priority_label
        if self.priority:
            return PRIORITY_LABELS.get(normalize_priority(self.priority), self.priority)
        return ""

    @property
    def chip_text(self) -> str:
        """Texto compacto exibido dentro da célula do dia no calendário."""
        prefix = f"{self.icon} "
        if self.time_str:
            prefix += f"{self.time_str} "
        clean_title = " ".join((self.title or "").split())
        return f"{prefix}{clean_title}".strip()


class CalendarService:
    """
    Agrega notas do diário, agendamentos e tarefas por data ou período
    para exibição integrada no Calendário.
    """

    def __init__(
        self,
        db_path: Optional[str] = None,
        diary_service: Optional[DiaryService] = None,
        schedule_service: Optional[ScheduleService] = None,
        task_service: Optional[TaskService] = None,
    ):
        resolved_db = (
            db_path
            or (diary_service.db_path if diary_service is not None else None)
            or (task_service.db_path if task_service is not None else None)
            or (schedule_service.db_path if schedule_service is not None else None)
            or config.DB_PATH
        )
        self.db_path = resolved_db
        self.diary_service = diary_service or DiaryService(db_path=self.db_path)
        self.schedule_service = schedule_service or ScheduleService(db_path=self.db_path)
        self.task_service = task_service or TaskService(db_path=self.db_path)

    @staticmethod
    def is_task_classified_as_schedule(task: Task) -> bool:
        """
        Determina se um registro de `tarefas` deve ser apresentado visualmente como
        Agendamento (possui horário marcado, lembrete ativo ou origem em agendamento)
        ou como Tarefa.
        """
        return bool(
            task.legacy_schedule_id is not None
            or (task.due_time or "").strip()
            or task.reminder_enabled
            or int(getattr(task, "active_reminders_count", 0) or 0) > 0
        )

    @staticmethod
    def _build_note_event(entry: DiaryEntry) -> Optional[CalendarEvent]:
        content = entry.content or ""
        imgs = extract_image_paths_from_formatting(getattr(entry, "formatting_json", ""))
        if not content.strip() and not imgs:
            return None

        words = len(content.split()) if content.strip() else 0
        first_line = ""
        for ln in content.splitlines():
            stripped = ln.strip()
            if stripped:
                first_line = stripped
                break

        if first_line:
            title = first_line[:60] + ("..." if len(first_line) > 60 else "")
        else:
            title = f"Anotação com {len(imgs)} {'imagem' if len(imgs) == 1 else 'imagens'}"

        subtitle_parts = []
        if words:
            subtitle_parts.append(f"{words} {'palavra' if words == 1 else 'palavras'}")
        if imgs:
            subtitle_parts.append(f"🖼️ {len(imgs)} {'imagem' if len(imgs) == 1 else 'imagens'}")
        if entry.updated_at:
            subtitle_parts.append(f"Alterado: {entry.updated_at}")

        return CalendarEvent(
            event_type="note",
            date_iso=entry.entry_date,
            title=title,
            source="diary",
            item_id=entry.id,
            subtitle=" | ".join(subtitle_parts),
            image_count=len(imgs),
            word_count=words,
            raw_obj=entry,
        )

    @staticmethod
    def _build_schedule_event(sched: Schedule, now: datetime.datetime) -> CalendarEvent:
        today_iso = now.strftime("%Y-%m-%d")
        now_hm = now.strftime("%H:%M")
        is_completed = sched.status == "concluido"
        is_canceled = sched.status == "cancelado"
        is_overdue = (
            sched.status == "pendente"
            and bool(sched.schedule_date)
            and (
                sched.schedule_date < today_iso
                or (
                    sched.schedule_date == today_iso
                    and bool(sched.schedule_time)
                    and sched.schedule_time < now_hm
                )
            )
        )
        preview = " ".join((sched.content or "").split())
        if len(preview) > 120:
            preview = preview[:117] + "..."
        return CalendarEvent(
            event_type="schedule",
            date_iso=sched.schedule_date,
            title=sched.title,
            source="schedule",
            item_id=sched.id,
            time_str=(sched.schedule_time or "").strip(),
            status=sched.status,
            priority=sched.priority,
            subtitle=preview,
            is_overdue=is_overdue,
            is_completed=is_completed,
            is_canceled=is_canceled,
            raw_obj=sched,
        )

    def _build_task_event(
        self,
        task: Task,
        target_date: str,
        now: datetime.datetime,
        override_type: Optional[str] = None,
        override_time: Optional[str] = None,
        source: str = "task",
        extra_subtitle: str = "",
    ) -> CalendarEvent:
        ev_type = override_type or (
            "schedule" if self.is_task_classified_as_schedule(task) else "task"
        )
        time_str = (override_time if override_time is not None else task.due_time or "").strip()

        subtitle = extra_subtitle
        if not subtitle:
            if task.last_update_note and task.last_update_note.strip():
                clean_last = " ".join(task.last_update_note.split())
                subtitle = f"Último andamento: {clean_last[:110]}"
            elif task.description and task.description.strip():
                clean_desc = " ".join(task.description.split())
                subtitle = clean_desc[:110]

        return CalendarEvent(
            event_type=ev_type,
            date_iso=target_date,
            title=task.title,
            source=source,
            item_id=task.id,
            time_str=time_str,
            status=task.status,
            priority=task.priority,
            subtitle=subtitle,
            is_overdue=task.is_overdue(now=now),
            is_completed=task.is_completed,
            is_canceled=task.is_canceled,
            category=task.category or "",
            history_count=int(task.history_count or 0),
            raw_obj=task,
        )

    @staticmethod
    def _sort_day_events(events: List[CalendarEvent]) -> List[CalendarEvent]:
        """Ordena os eventos de um dia de forma clara: Agendamentos (por horário), Tarefas (por urgência), Notas."""
        type_rank = {"schedule": 0, "task": 1, "note": 2}
        return sorted(
            events,
            key=lambda e: (
                type_rank.get(e.event_type, 9),
                1 if (e.is_completed or e.is_canceled) else 0,
                0 if e.is_overdue else 1,
                e.time_str or "99:99",
                -PRIORITY_ORDER.get(normalize_priority(e.priority), 2) if e.priority else 0,
                (e.title or "").lower(),
                e.item_id or 0,
            ),
        )

    def get_events_for_range(
        self,
        user_id: int,
        start_date_iso: str,
        end_date_iso: str,
        event_filter: str = "all",
        now: Optional[datetime.datetime] = None,
    ) -> Dict[str, List[CalendarEvent]]:
        """
        Retorna todos os eventos do usuário no intervalo fechado `[start_date_iso, end_date_iso]`
        agrupados por data ISO (`YYYY-MM-DD`).

        `event_filter`: `"all"` | `"note"` | `"schedule"` | `"task"`.
        """
        ref_now = now or datetime.datetime.now()
        filt = (event_filter or "all").strip().lower()
        by_date: Dict[str, List[CalendarEvent]] = {}

        def _add(ev: CalendarEvent):
            if not ev.date_iso:
                return
            if filt != "all" and ev.event_type != filt:
                return
            by_date.setdefault(ev.date_iso, []).append(ev)

        conn = get_connection(self.db_path)
        try:
            # 1. Notas do Diário (diaries)
            if filt in ("all", "note"):
                diary_rows = conn.execute(
                    """
                    SELECT d.*, u.full_name as author_name
                    FROM diaries d
                    JOIN users u ON d.user_id = u.id
                    WHERE d.user_id = ?
                      AND d.entry_date >= ?
                      AND d.entry_date <= ?
                    ORDER BY d.entry_date ASC
                    """,
                    (user_id, start_date_iso, end_date_iso),
                ).fetchall()
                for row in diary_rows:
                    entry = DiaryEntry.from_row(row)
                    ev = self._build_note_event(entry)
                    if ev is not None:
                        _add(ev)

            # 2. Agendamentos diretos na tabela `schedules` sem correspondência em `tarefas`
            if filt in ("all", "schedule"):
                sched_rows = conn.execute(
                    """
                    SELECT s.*, u.full_name as user_name
                    FROM schedules s
                    LEFT JOIN users u ON u.id = s.user_id
                    LEFT JOIN tarefas t
                        ON t.legacy_schedule_id = s.id AND t.user_id = s.user_id
                    WHERE s.user_id = ?
                      AND t.id IS NULL
                      AND s.schedule_date >= ?
                      AND s.schedule_date <= ?
                    ORDER BY s.schedule_date ASC, s.schedule_time ASC
                    """,
                    (user_id, start_date_iso, end_date_iso),
                ).fetchall()
                for row in sched_rows:
                    sched = Schedule.from_row(row)
                    _add(self._build_schedule_event(sched, ref_now))

            # 3. Tarefas e Agendamentos da tabela `tarefas` + lembretes customizados
            if filt in ("all", "schedule", "task"):
                task_rows = conn.execute(
                    """
                    SELECT
                        t.*,
                        (
                            SELECT h.note FROM historico_tarefas h
                            WHERE h.task_id = t.id
                            ORDER BY h.created_at DESC, h.id DESC LIMIT 1
                        ) AS last_update_note,
                        (
                            SELECT h.created_at FROM historico_tarefas h
                            WHERE h.task_id = t.id
                            ORDER BY h.created_at DESC, h.id DESC LIMIT 1
                        ) AS last_update_at,
                        (
                            SELECT COUNT(*) FROM historico_tarefas h WHERE h.task_id = t.id
                        ) AS history_count,
                        (
                            SELECT COUNT(*) FROM lembretes_tarefas r
                            WHERE r.task_id = t.id AND r.is_active = 1
                        ) AS active_reminders_count,
                        (
                            SELECT r.remind_time FROM lembretes_tarefas r
                            WHERE r.task_id = t.id
                              AND r.is_active = 1
                              AND r.remind_time != ''
                            ORDER BY r.id ASC LIMIT 1
                        ) AS first_reminder_time
                    FROM tarefas t
                    WHERE t.user_id = ?
                      AND COALESCE(NULLIF(t.due_date, ''), NULLIF(t.start_date, '')) >= ?
                      AND COALESCE(NULLIF(t.due_date, ''), NULLIF(t.start_date, '')) <= ?
                    ORDER BY COALESCE(NULLIF(t.due_date, ''), NULLIF(t.start_date, '')) ASC,
                             t.due_time ASC, t.id ASC
                    """,
                    (user_id, start_date_iso, end_date_iso),
                ).fetchall()

                # Guarda a data principal de cada tarefa já adicionada para evitar duplicata com lembrete no mesmo dia
                task_primary_dates: Dict[int, str] = {}
                for row in task_rows:
                    task = TaskService._row_to_task(row)
                    target_date = (task.due_date or task.start_date or "").strip()
                    if not target_date:
                        continue
                    task_primary_dates[task.id] = target_date
                    ev_time = (task.due_time or "").strip()
                    if not ev_time and self.is_task_classified_as_schedule(task):
                        ev_time = (row["first_reminder_time"] or "").strip()
                    _add(
                        self._build_task_event(
                            task=task,
                            target_date=target_date,
                            now=ref_now,
                            override_time=ev_time,
                            source="task",
                        )
                    )

                # Lembretes customizados cuja data (`remind_date`) cai no período e difere da data principal
                if filt in ("all", "schedule"):
                    rem_rows = conn.execute(
                        """
                        SELECT
                            r.id AS rem_id,
                            r.remind_date,
                            r.remind_time,
                            t.*,
                            (
                                SELECT h.note FROM historico_tarefas h
                                WHERE h.task_id = t.id
                                ORDER BY h.created_at DESC, h.id DESC LIMIT 1
                            ) AS last_update_note,
                            (
                                SELECT h.created_at FROM historico_tarefas h
                                WHERE h.task_id = t.id
                                ORDER BY h.created_at DESC, h.id DESC LIMIT 1
                            ) AS last_update_at,
                            (
                                SELECT COUNT(*) FROM historico_tarefas h WHERE h.task_id = t.id
                            ) AS history_count,
                            (
                                SELECT COUNT(*) FROM lembretes_tarefas r2
                                WHERE r2.task_id = t.id AND r2.is_active = 1
                            ) AS active_reminders_count
                        FROM lembretes_tarefas r
                        JOIN tarefas t ON t.id = r.task_id
                        WHERE t.user_id = ?
                          AND r.reminder_type = 'custom'
                          AND r.is_active = 1
                          AND r.remind_date >= ?
                          AND r.remind_date <= ?
                        ORDER BY r.remind_date ASC, r.remind_time ASC
                        """,
                        (user_id, start_date_iso, end_date_iso),
                    ).fetchall()
                    seen_rem_keys = set()
                    for row in rem_rows:
                        task = TaskService._row_to_task(row)
                        rem_date = (row["remind_date"] or "").strip()
                        rem_time = (row["remind_time"] or "").strip()
                        if not rem_date:
                            continue
                        primary_date = task_primary_dates.get(
                            task.id, (task.due_date or task.start_date or "").strip()
                        )
                        if rem_date == primary_date:
                            continue
                        dedup_key = (task.id, rem_date, rem_time)
                        if dedup_key in seen_rem_keys:
                            continue
                        seen_rem_keys.add(dedup_key)
                        due_info = (
                            f"Lembrete agendado (prazo: {format_iso_date_br(task.due_date)})"
                            if task.due_date
                            else "Lembrete agendado da tarefa"
                        )
                        _add(
                            self._build_task_event(
                                task=task,
                                target_date=rem_date,
                                now=ref_now,
                                override_type="schedule",
                                override_time=rem_time,
                                source="task_reminder",
                                extra_subtitle=due_info,
                            )
                        )
        finally:
            conn.close()

        for d_iso in list(by_date.keys()):
            by_date[d_iso] = self._sort_day_events(by_date[d_iso])
        return by_date

    def get_events_for_month(
        self,
        user_id: int,
        year: int,
        month: int,
        event_filter: str = "all",
        now: Optional[datetime.datetime] = None,
    ) -> Dict[str, List[CalendarEvent]]:
        """Retorna todos os eventos do mês especificado (`YYYY-MM-01` .. último dia do mês)."""
        last_day = calendar.monthrange(year, month)[1]
        start_iso = f"{year:04d}-{month:02d}-01"
        end_iso = f"{year:04d}-{month:02d}-{last_day:02d}"
        return self.get_events_for_range(
            user_id=user_id,
            start_date_iso=start_iso,
            end_date_iso=end_iso,
            event_filter=event_filter,
            now=now,
        )

    def get_events_for_date(
        self,
        user_id: int,
        date_iso: str,
        event_filter: str = "all",
        now: Optional[datetime.datetime] = None,
    ) -> List[CalendarEvent]:
        """Retorna todos os eventos de uma única data ISO."""
        res = self.get_events_for_range(
            user_id=user_id,
            start_date_iso=date_iso,
            end_date_iso=date_iso,
            event_filter=event_filter,
            now=now,
        )
        return res.get(date_iso, [])

    @staticmethod
    def summarize_events(
        events_by_date: Dict[str, List[CalendarEvent]],
        month_prefix: Optional[str] = None,
    ) -> Dict[str, int]:
        """Conta quantas notas, agendamentos e tarefas existem no conjunto (opcionalmente filtrado por `YYYY-MM`)."""
        counts = {"total": 0, "note": 0, "schedule": 0, "task": 0, "days": 0}
        for d_iso, evs in events_by_date.items():
            if month_prefix and not d_iso.startswith(month_prefix):
                continue
            if evs:
                counts["days"] += 1
            for ev in evs:
                counts["total"] += 1
                if ev.event_type in counts:
                    counts[ev.event_type] += 1
        return counts
