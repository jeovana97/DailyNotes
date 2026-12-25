"""
Testes automatizados para a evolução do Calendário:
1. Integração de Notas, Agendamentos e Tarefas (`CalendarService`), sem duplicatas nem perda de notas.
2. Adaptação completa a todos os 11 temas (Claro, Escuro, 9 coloridos e Personalizado) com contraste WCAG.
3. Renderização do `CalendarWidget` (chips diferenciados, '+N mais', destaque Hoje/Selecionado, hover e refresh_theme).
4. Integração ponta a ponta na `HistoryView` e `MainWindow` (abertura de detalhes de Nota, Agendamento e Tarefa,
   atualização automática ao criar/editar/concluir/excluir e troca imediata de tema).
"""

import datetime
import os
import tempfile
import unittest

import customtkinter as ctk

import config
from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.calendar_service import CalendarEvent, CalendarService
from services.diary_service import DiaryService
from services.schedule_service import ScheduleService
from services.task_service import TaskService
from utils.theme_manager import (
    DEFAULT_VISUAL_SETTINGS,
    THEME_KEYS_ORDER,
    apply_visual_settings_globally,
    build_calendar_palette,
    contrast_ratio,
    get_theme_preset,
)
from views.components.calendar_dialogs import DayEventsDialog, ScheduleDetailDialog
from views.components.calendar_widget import CalendarWidget
from views.components.dialogs import DiaryNoteReaderDialog
from views.components.task_dialogs import TaskDetailDialog
from views.history_view import HistoryView
from views.main_window import MainWindow


class TestCalendarIntegration(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "test_calendar.db")
        init_db(self.db_path)

        # Garante estado visual padrão limpo antes de cada teste
        apply_visual_settings_globally(DEFAULT_VISUAL_SETTINGS, apply_ctk_mode=False)

        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.schedule_service = ScheduleService(db_path=self.db_path)
        self.task_service = TaskService(db_path=self.db_path)
        self.calendar_service = CalendarService(
            db_path=self.db_path,
            diary_service=self.diary_service,
            schedule_service=self.schedule_service,
            task_service=self.task_service,
        )

        self.user, _ = self.auth_service.create_initial_admin(
            username="cal_user",
            full_name="Usuário Calendário",
            password="Password@123",
            cpf="52998224725",
        )
        self.assertIsNotNone(self.user)

    def tearDown(self):
        apply_visual_settings_globally(DEFAULT_VISUAL_SETTINGS, apply_ctk_mode=False)
        self.temp_dir.cleanup()

    # ==========================================================================
    # 1. SERVIÇO UNIFICADO DE EVENTOS DO CALENDÁRIO
    # ==========================================================================

    def test_calendar_service_aggregates_notes_schedules_tasks_and_deduplicates(self):
        target_day = "2026-12-15"
        other_day = "2026-12-18"
        reminder_day = "2026-12-14"

        # 1. Nota do diário
        saved_note = self.diary_service.save_entry(
            self.user.id, target_day, "Reunião de planejamento anual\nPontos principais do trimestre."
        )
        self.assertIsNotNone(saved_note)

        # 2. Agendamento direto na tabela `schedules`
        sched, _ = self.schedule_service.create_schedule(
            user_id=self.user.id,
            title="Consulta médica",
            content="Levar exames recentes",
            schedule_date=target_day,
            schedule_time="10:30",
            priority="alta",
        )
        self.assertIsNotNone(sched)

        # 3. Tarefa pura (sem horário e sem lembrete)
        task_plain, _ = self.task_service.create_task(
            user_id=self.user.id,
            title="Revisar relatório financeiro",
            description="Conferir fechamento mensal",
            due_date=target_day,
            priority="media",
            status="em_andamento",
            reminder_enabled=False,
        )
        self.assertIsNotNone(task_plain)

        # 4. Tarefa com horário marcado + lembrete customizado em outra data
        task_sched, _ = self.task_service.create_task(
            user_id=self.user.id,
            title="Apresentação para diretoria",
            description="Slides prontos",
            due_date=other_day,
            due_time="15:00",
            priority="urgente",
            reminder_enabled=True,
            reminders=[
                {
                    "reminder_type": "custom",
                    "remind_date": reminder_day,
                    "remind_time": "09:00",
                    "repeat_interval": "none",
                    "is_active": True,
                }
            ],
        )
        self.assertIsNotNone(task_sched)

        events_month = self.calendar_service.get_events_for_month(
            self.user.id,
            2026,
            12,
            now=datetime.datetime(2026, 12, 14, 8, 0),
        )

        # Dia 15 deve ter os 3 tipos bem diferenciados: Nota, Agendamento e Tarefa
        day15 = events_month.get(target_day, [])
        types15 = {ev.event_type for ev in day15}
        self.assertEqual(types15, {"note", "schedule", "task"})

        # Dia 18 deve ter a tarefa agendada com horário 15:00
        day18 = events_month.get(other_day, [])
        self.assertEqual(len(day18), 1)
        self.assertEqual(day18[0].event_type, "schedule")
        self.assertEqual(day18[0].source, "task")
        self.assertEqual(day18[0].time_str, "15:00")

        # Dia 14 deve ter o lembrete customizado da tarefa
        day14 = events_month.get(reminder_day, [])
        self.assertEqual(len(day14), 1)
        self.assertEqual(day14[0].event_type, "schedule")
        self.assertEqual(day14[0].source, "task_reminder")
        self.assertEqual(day14[0].item_id, task_sched.id)

        # Resumo mensal
        summary = CalendarService.summarize_events(events_month, month_prefix="2026-12-")
        self.assertEqual(summary["note"], 1)
        self.assertEqual(summary["schedule"], 3)
        self.assertEqual(summary["task"], 1)
        self.assertEqual(summary["total"], 5)

        # Ao migrar schedules legados (init_db novamente), não deve duplicar o agendamento do dia 15
        init_db(self.db_path)
        events_after_migration = self.calendar_service.get_events_for_month(
            self.user.id, 2026, 12, now=datetime.datetime(2026, 12, 14, 8, 0)
        )
        day15_after = events_after_migration.get(target_day, [])
        sched_titles_15 = [e.title for e in day15_after if e.title == "Consulta médica"]
        self.assertEqual(len(sched_titles_15), 1, "Agendamento migrado não pode aparecer duplicado")

        # Filtros por tipo
        only_notes = self.calendar_service.get_events_for_month(self.user.id, 2026, 12, event_filter="note")
        self.assertEqual(len(only_notes.get(target_day, [])), 1)
        self.assertEqual(only_notes[target_day][0].event_type, "note")

        only_tasks = self.calendar_service.get_events_for_month(self.user.id, 2026, 12, event_filter="task")
        self.assertEqual(len(only_tasks.get(target_day, [])), 1)
        self.assertEqual(only_tasks[target_day][0].event_type, "task")

        # Excluir tarefa não altera a nota do mesmo dia
        ok_del, _ = self.task_service.delete_task(task_plain.id, self.user.id)
        self.assertTrue(ok_del)
        entry_check = self.diary_service.get_entry_by_date(self.user.id, target_day)
        self.assertIsNotNone(entry_check)
        self.assertIn("Reunião de planejamento anual", entry_check.content)

    # ==========================================================================
    # 2. PALETA DE TEMAS E CONTRASTE WCAG EM TODOS OS 11 TEMAS + PERSONALIZADO
    # ==========================================================================

    def test_calendar_palette_supports_all_11_themes_and_custom_colors_with_contrast(self):
        for theme_key in THEME_KEYS_ORDER:
            preset = get_theme_preset(theme_key)
            settings = dict(DEFAULT_VISUAL_SETTINGS)
            settings["tema"] = theme_key
            settings.update(
                {k: v for k, v in preset.items() if k.startswith("cor_")}
            )
            pal = build_calendar_palette(settings)

            # Cores de base devem refletir exatamente as cores do tema selecionado
            self.assertEqual(pal["calendar_bg"], preset["cor_painel"].upper())
            self.assertEqual(pal["header_bg"], preset["cor_menu"].upper())
            self.assertEqual(pal["calendar_border"], preset["cor_borda"].upper())
            self.assertEqual(pal["today_badge_bg"], preset["cor_destaque"].upper())
            self.assertEqual(pal["nav_btn_bg"], preset["cor_botao"].upper())

            # Diferenciação visual entre Nota, Agendamento e Tarefa
            self.assertEqual(
                len({pal["note_accent"], pal["schedule_accent"], pal["task_accent"]}),
                3,
                f"Cores de Nota/Agendamento/Tarefa devem ser distintas no tema {theme_key}",
            )

            # Contraste mínimo legível nos pares principais
            self.assertGreaterEqual(contrast_ratio(pal["day_number_fg"], pal["cell_bg"]), 4.5)
            self.assertGreaterEqual(contrast_ratio(pal["header_text"], pal["header_bg"]), 4.2)
            self.assertGreaterEqual(contrast_ratio(pal["today_badge_fg"], pal["today_badge_bg"]), 4.5)
            self.assertGreaterEqual(contrast_ratio(pal["selected_day_fg"], pal["selected_bg"]), 4.5)
            self.assertGreaterEqual(contrast_ratio(pal["nav_btn_fg"], pal["nav_btn_bg"]), 4.5)
            self.assertGreaterEqual(contrast_ratio(pal["note_fg"], pal["note_bg"]), 4.5)
            self.assertGreaterEqual(contrast_ratio(pal["schedule_fg"], pal["schedule_bg"]), 4.5)
            self.assertGreaterEqual(contrast_ratio(pal["task_fg"], pal["task_bg"]), 4.5)

        # Tema personalizado com cores próprias definidas pelo usuário
        custom_settings = dict(DEFAULT_VISUAL_SETTINGS)
        custom_settings.update(
            {
                "tema": "personalizado",
                "cor_fundo": "#121826",
                "cor_painel": "#1B2436",
                "cor_menu": "#162033",
                "cor_botao": "#2B3954",
                "cor_texto": "#F1F5F9",
                "cor_destaque": "#EC4899",
                "cor_borda": "#475569",
            }
        )
        pal_custom = build_calendar_palette(custom_settings)
        self.assertEqual(pal_custom["calendar_bg"], "#1B2436")
        self.assertEqual(pal_custom["header_bg"], "#162033")
        self.assertEqual(pal_custom["today_badge_bg"], "#EC4899")
        self.assertGreaterEqual(contrast_ratio(pal_custom["today_badge_fg"], pal_custom["today_badge_bg"]), 4.5)
        self.assertGreaterEqual(contrast_ratio(pal_custom["day_number_fg"], pal_custom["cell_bg"]), 4.5)

    # ==========================================================================
    # 3. WIDGET DO CALENDÁRIO (EVENTOS, OVERFLOW '+N MAIS' E TROCA DE TEMA)
    # ==========================================================================

    def test_calendar_widget_events_overflow_callbacks_and_live_theme_refresh(self):
        root = ctk.CTk()
        root.withdraw()
        try:
            clicked_events = []
            more_dates = []
            cal = CalendarWidget(
                root,
                on_event_clicked=lambda ev: clicked_events.append(ev),
                on_more_clicked=lambda d: more_dates.append(d),
                selected_date_iso="2026-12-15",
                max_visible_events=3,
            )
            cal.pack(fill="both", expand=True)

            # Dia com 5 registros (acima do limite de 3 -> deve mostrar 2 chips + '+3 mais')
            events_15 = [
                CalendarEvent(event_type="schedule", date_iso="2026-12-15", title="Reunião 09h", source="schedule", item_id=1, time_str="09:00"),
                CalendarEvent(event_type="task", date_iso="2026-12-15", title="Enviar boleto", source="task", item_id=2),
                CalendarEvent(event_type="note", date_iso="2026-12-15", title="Anotação do dia", source="diary", item_id=3),
                CalendarEvent(event_type="task", date_iso="2026-12-15", title="Revisar PR", source="task", item_id=4),
                CalendarEvent(event_type="schedule", date_iso="2026-12-15", title="Dentista", source="schedule", item_id=5, time_str="17:00"),
            ]
            cal.set_month_events({"2026-12-15": events_15})
            root.update()

            cell_15 = cal.day_cells["2026-12-15"]
            self.assertEqual(len(cell_15["events"]), 5)
            self.assertEqual(len(cell_15["event_chips"]), 2)
            self.assertIsNotNone(cell_15["more_chip"])
            self.assertIn("+3 mais", cell_15["more_chip"].cget("text"))

            # Clique no chip de evento e no '+N mais'
            cal._on_event_chip_clicked("2026-12-15", events_15[0])
            self.assertEqual(len(clicked_events), 1)
            self.assertEqual(clicked_events[0].title, "Reunião 09h")

            cal._on_more_chip_clicked("2026-12-15")
            self.assertEqual(more_dates, ["2026-12-15"])

            # Troca imediata de tema: Claro -> Escuro -> Personalizado
            dark_cfg = dict(DEFAULT_VISUAL_SETTINGS)
            dark_cfg.update(get_theme_preset("escuro"))
            dark_cfg["tema"] = "escuro"
            apply_visual_settings_globally(dark_cfg, apply_ctk_mode=True)
            cal.refresh_theme()
            root.update()
            self.assertEqual(cal.cget("fg_color"), "#1E293B")
            self.assertEqual(cal.weekdays_frame.cget("fg_color"), "#0F172A")

            custom_cfg = dict(DEFAULT_VISUAL_SETTINGS)
            custom_cfg.update(
                {
                    "tema": "personalizado",
                    "cor_fundo": "#FDF2F8",
                    "cor_painel": "#FFF1F2",
                    "cor_menu": "#FCE7F3",
                    "cor_botao": "#FBCFE8",
                    "cor_texto": "#500724",
                    "cor_destaque": "#DB2777",
                    "cor_borda": "#F9A8D4",
                }
            )
            apply_visual_settings_globally(custom_cfg, apply_ctk_mode=True)
            cal.refresh_theme()
            root.update()
            self.assertEqual(cal.cget("fg_color"), "#FFF1F2")
            self.assertEqual(cal.weekdays_frame.cget("fg_color"), "#FCE7F3")
            self.assertEqual(cal.btn_today.cget("fg_color"), "#DB2777")
            self.assertEqual(cal.btn_prev_month.cget("fg_color"), "#FBCFE8")
        finally:
            root.destroy()

    # ==========================================================================
    # 4. HISTORY VIEW E MAIN WINDOW (DETALHES, AUTO-ATUALIZAÇÃO E TEMAS AO VIVO)
    # ==========================================================================

    def test_history_view_opens_note_task_schedule_updates_automatically_and_follows_theme(self):
        target_day = "2026-12-16"
        self.diary_service.save_entry(self.user.id, target_day, "Anotação importante de dezembro")
        sched, _ = self.schedule_service.create_schedule(
            user_id=self.user.id,
            title="Compromisso Banco",
            content="Assinar contrato",
            schedule_date=target_day,
            schedule_time="11:00",
        )
        task, _ = self.task_service.create_task(
            user_id=self.user.id,
            title="Implementar rotina de fechamento",
            description="Validar SQL",
            due_date=target_day,
            priority="alta",
        )
        self.task_service.add_progress_update(
            task.id, self.user.id, "Primeiro passo concluído com sucesso"
        )

        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app._on_login_success(self.user)
            app.navigate_to("history", initial_date=target_day)
            app.update()

            view = app.active_view
            self.assertIsInstance(view, HistoryView)
            events_16 = view._events_by_date.get(target_day, [])
            self.assertEqual({e.event_type for e in events_16}, {"note", "schedule", "task"})

            # 1. Clicar na Nota abre DiaryNoteReaderDialog
            note_ev = next(e for e in events_16 if e.event_type == "note")
            view._open_calendar_event(note_ev)
            app.update()
            self.assertIsInstance(view._reader_dialog, DiaryNoteReaderDialog)
            self.assertTrue(view._reader_dialog.winfo_exists())
            view._reader_dialog.destroy()

            # 2. Clicar na Tarefa abre TaskDetailDialog com histórico visível
            task_ev = next(e for e in events_16 if e.event_type == "task")
            view._open_calendar_event(task_ev)
            app.update()
            self.assertIsInstance(view._task_detail_dialog, TaskDetailDialog)
            self.assertTrue(view._task_detail_dialog.winfo_exists())
            self.assertGreaterEqual(len(view._task_detail_dialog.task.history), 2)

            # Concluir tarefa pelo diálogo -> calendário atualiza automaticamente
            self.task_service.complete_task(task.id, self.user.id, note="Finalizada")
            view._task_detail_dialog._notify_parent_changed()
            app.update()
            refreshed_task_ev = next(
                e for e in view._events_by_date[target_day] if e.item_id == task.id and e.source == "task"
            )
            self.assertTrue(refreshed_task_ev.is_completed)
            view._task_detail_dialog.destroy()

            # 3. Clicar no Agendamento (tabela schedules) abre ScheduleDetailDialog
            sched_ev = next(e for e in events_16 if e.source == "schedule")
            view._open_calendar_event(sched_ev)
            app.update()
            self.assertIsInstance(view._schedule_detail_dialog, ScheduleDetailDialog)
            self.assertTrue(view._schedule_detail_dialog.winfo_exists())
            # Excluir agendamento e notificar -> calendário remove imediatamente
            self.schedule_service.delete_schedule(sched.id, self.user.id)
            view._schedule_detail_dialog._notify_changed()
            view._schedule_detail_dialog.destroy()
            app.update()
            self.assertFalse(
                any(e.source == "schedule" and e.item_id == sched.id for e in view._events_by_date.get(target_day, []))
            )

            # 4. Abrir janela '+N mais' (DayEventsDialog)
            day_dlg = view._open_day_events_dialog(target_day)
            app.update()
            self.assertIsInstance(day_dlg, DayEventsDialog)
            self.assertTrue(day_dlg.winfo_exists())

            # 5. Confirma remoção do switch antigo do menu principal e troca imediata de tema sem reiniciar
            self.assertFalse(hasattr(app, "switch_theme"))

            dark_cfg = dict(DEFAULT_VISUAL_SETTINGS)
            dark_cfg.update(get_theme_preset("escuro"))
            dark_cfg["tema"] = "escuro"
            apply_visual_settings_globally(dark_cfg, apply_ctk_mode=True)
            view.refresh_theme()
            app.update()
            self.assertEqual(view.calendar_widget.cget("fg_color"), "#1E293B")
            self.assertEqual(day_dlg.cget("fg_color"), config.COLORS["bg_dark"])
            day_dlg.destroy()

            # Aplica tema Roxo via apply_visual_settings preservando a tela HistoryView e a data
            roxo_cfg = dict(DEFAULT_VISUAL_SETTINGS)
            roxo_cfg.update(get_theme_preset("roxo"))
            roxo_cfg["tema"] = "roxo"
            app.apply_visual_settings(roxo_cfg, persisted=True)
            app.update()
            self.assertIsInstance(app.active_view, HistoryView)
            self.assertEqual(app.active_view.selected_date_iso, target_day)
            self.assertEqual(app.active_view.calendar_widget.btn_today.cget("fg_color"), "#7C3AED")
            self.assertEqual(app.active_view.calendar_widget.weekdays_frame.cget("fg_color"), "#EDE9FE")
        finally:
            app.destroy()


if __name__ == "__main__":
    unittest.main()
