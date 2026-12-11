"""
Testes unitários e de integração das máscaras padronizadas de Data (DD/MM/AAAA)
e Horário (HH:MM) e da validação estrita em todas as telas do aplicativo.
"""

import datetime
import os
import tempfile
import types
import unittest
from unittest.mock import patch

import customtkinter as ctk

import config
from database.migrations import init_db
from services.authentication_service import AuthenticationService
from utils.input_masks import (
    DATE_MASK_PLACEHOLDER,
    DATE_QUICK_SHORTCUTS,
    TIME_MASK_PLACEHOLDER,
    attach_cpf_mask,
    attach_date_mask,
    attach_time_mask,
    format_date_digits,
    format_time_digits,
    normalize_pasted_date,
    normalize_pasted_time,
    resolve_date_shortcut,
    validate_br_date_strict,
    validate_hm_time_strict,
)
from utils.validators import validate_time
from views.components.calendar_widget import CalendarWidget
from views.components.task_dialogs import TaskFormDialog
from views.main_window import MainWindow


def _send_key(controller, char: str = "", keysym: str = "", state: int = 0):
    """Dispara o handler de tecla do controlador de máscara simulando digitação real."""
    ev = types.SimpleNamespace(char=char, keysym=keysym or char, state=state)
    return controller._on_key_press(ev)


def _type_string(controller, text: str, state: int = 0):
    for ch in text:
        _send_key(controller, char=ch, keysym=ch, state=state)


class TestInputMasksPure(unittest.TestCase):
    def test_format_date_and_time_digits(self):
        self.assertEqual(format_date_digits(""), "")
        self.assertEqual(format_date_digits("0"), "0")
        self.assertEqual(format_date_digits("05", trailing_sep=False), "05")
        self.assertEqual(format_date_digits("05", trailing_sep=True), "05/")
        self.assertEqual(format_date_digits("051", trailing_sep=True), "05/1")
        self.assertEqual(format_date_digits("0512", trailing_sep=True), "05/12/")
        self.assertEqual(format_date_digits("05122026", trailing_sep=True), "05/12/2026")
        self.assertEqual(format_date_digits("05122026999", trailing_sep=True), "05/12/2026")

        self.assertEqual(format_time_digits(""), "")
        self.assertEqual(format_time_digits("1"), "1")
        self.assertEqual(format_time_digits("14", trailing_sep=False), "14")
        self.assertEqual(format_time_digits("14", trailing_sep=True), "14:")
        self.assertEqual(format_time_digits("143", trailing_sep=True), "14:3")
        self.assertEqual(format_time_digits("1430", trailing_sep=True), "14:30")
        self.assertEqual(format_time_digits("143099", trailing_sep=True), "14:30")

    def test_normalize_pasted_values(self):
        self.assertEqual(normalize_pasted_date("2026-12-25"), "25/12/2026")
        self.assertEqual(normalize_pasted_date("5/3/2026"), "05/03/2026")
        self.assertEqual(normalize_pasted_date("25122026"), "25/12/2026")
        self.assertEqual(normalize_pasted_date("25-12-2026"), "25/12/2026")

        self.assertEqual(normalize_pasted_time("9:5"), "09:05")
        self.assertEqual(normalize_pasted_time("14:30:59"), "14:30")
        self.assertEqual(normalize_pasted_time("14h30"), "14:30")
        self.assertEqual(normalize_pasted_time("0845"), "08:45")

    def test_strict_date_and_time_validation(self):
        # Datas válidas (inclusive ano bissexto)
        ok, iso, err = validate_br_date_strict("29/02/2024")
        self.assertTrue(ok)
        self.assertEqual(iso, "2024-02-29")
        self.assertEqual(err, "")

        ok_empty, iso_empty, _ = validate_br_date_strict("", allow_empty=True)
        self.assertTrue(ok_empty)
        self.assertEqual(iso_empty, "")

        # Datas inválidas / incompletas / inexistentes
        for invalid in (
            "",
            "29/02/2025",  # ano não bissexto
            "31/02/2026",
            "31/04/2026",
            "00/01/2026",
            "15/13/2026",
            "15/05",
            "15/05/26",
            "5/3/2026",
            "ab/cd/efgh",
        ):
            ok, _, err = validate_br_date_strict(invalid, allow_empty=False)
            self.assertFalse(ok, f"Deveria rejeitar data inválida: {invalid}")
            self.assertTrue(bool(err))

        # Horários válidos
        for valid_hm in ("00:00", "09:05", "14:30", "23:59"):
            ok, val, err = validate_hm_time_strict(valid_hm)
            self.assertTrue(ok)
            self.assertEqual(val, valid_hm)
            self.assertEqual(err, "")
            ok_v, _ = validate_time(valid_hm)
            self.assertTrue(ok_v)

        # Horários inválidos / incompletos
        for invalid_hm in ("", "24:00", "25:10", "12:60", "14:", "14:3", "9:00", "ab:cd"):
            ok, _, err = validate_hm_time_strict(invalid_hm, allow_empty=False)
            self.assertFalse(ok, f"Deveria rejeitar horário inválido: {invalid_hm}")
            self.assertTrue(bool(err))
            ok_v, _ = validate_time(invalid_hm)
            self.assertFalse(ok_v)


class TestInputMasksInteractiveWidgets(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        ctk.set_appearance_mode("Dark")
        cls.root = ctk.CTk()
        cls.root.withdraw()

    @classmethod
    def tearDownClass(cls):
        cls.root.destroy()

    def test_date_mask_typing_numlock_backspace_paste_and_validation(self):
        entry = ctk.CTkEntry(self.root, placeholder_text=DATE_MASK_PLACEHOLDER)
        entry.pack()
        ctrl = attach_date_mask(entry, allow_empty=True)
        self.root.update()

        # Simula digitação contínua COM NumLock ligado no Windows (state=0x8), sem digitar '/'
        _type_string(ctrl, "05122026", state=0x8)
        self.assertEqual(entry.get(), "05/12/2026")

        # Bloqueia letras não-atalho e excesso de dígitos
        _type_string(ctrl, "bcdxyz99", state=0x8)
        self.assertEqual(entry.get(), "05/12/2026")

        # BackSpace fluido: 1 BackSpace = 1 dígito real (não trava na barra)
        for _ in range(4):
            _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "05/12")

        _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "05/1")
        _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "05")
        _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "0")
        _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "")

        # Atalho natural sem zero à esquerda: "5/3/2026" -> "05/03/2026" e "532026" -> "05/03/2026"
        _type_string(ctrl, "5/3/2026", state=0x8)
        self.assertEqual(entry.get(), "05/03/2026")
        entry.delete(0, "end")
        _type_string(ctrl, "582026", state=0x8)
        self.assertEqual(entry.get(), "05/08/2026")

        # Bloqueio preventivo de dia/mês impossíveis (ex.: dia 00, dia 32, mês 00, mês 15)
        entry.delete(0, "end")
        _type_string(ctrl, "00", state=0x8)  # dia 00 bloqueado -> fica "0"
        self.assertEqual(entry.get(), "0")
        entry.delete(0, "end")
        _type_string(ctrl, "32", state=0x8)  # dia 32 bloqueado -> fica "3"
        self.assertEqual(entry.get(), "3")
        _type_string(ctrl, "1", state=0x8)  # 31/
        self.assertEqual(entry.get(), "31/")
        _type_string(ctrl, "15", state=0x8)  # mês 15 bloqueado -> fica 31/1
        self.assertEqual(entry.get(), "31/1")

        # Data completa inexistente no calendário (31/02/2026): destaca borda de erro e falha validação
        entry.delete(0, "end")
        _type_string(ctrl, "31022026", state=0x8)
        self.assertEqual(entry.get(), "31/02/2026")
        self.assertEqual(entry.cget("border_color"), config.COLORS["danger"])
        ok, _, _ = ctrl.validate(field_name="Data Teste", allow_empty=False)
        self.assertFalse(ok)

        # Colagem de data ISO formata automaticamente para DD/MM/AAAA e limpa erro
        entry.delete(0, "end")
        self.root.clipboard_clear()
        self.root.clipboard_append("2026-12-25")
        ctrl._on_paste()
        self.assertEqual(entry.get(), "25/12/2026")
        ok, iso, _ = ctrl.validate(field_name="Data Teste", allow_empty=False)
        self.assertTrue(ok)
        self.assertEqual(iso, "2026-12-25")

        entry.destroy()

    def test_time_mask_typing_numlock_backspace_paste_and_validation(self):
        entry = ctk.CTkEntry(self.root, placeholder_text=TIME_MASK_PLACEHOLDER)
        entry.pack()
        ctrl = attach_time_mask(entry, allow_empty=True)
        self.root.update()

        # Digitação contínua sem ':' e com NumLock ligado
        _type_string(ctrl, "1430", state=0x8)
        self.assertEqual(entry.get(), "14:30")

        # Bloqueia letras e excesso de dígitos
        _type_string(ctrl, "xy99", state=0x8)
        self.assertEqual(entry.get(), "14:30")

        # BackSpace sobre ':' e dígitos
        _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "14:3")
        _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "14")
        _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "1")
        _send_key(ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(entry.get(), "")

        # Bloqueia hora > 23 e minuto > 59 durante digitação
        _type_string(ctrl, "25", state=0x8)  # 25h bloqueado -> fica "2"
        self.assertEqual(entry.get(), "2")
        _type_string(ctrl, "3", state=0x8)  # 23:
        self.assertEqual(entry.get(), "23:")
        _type_string(ctrl, "7", state=0x8)  # minuto 7x bloqueado
        self.assertEqual(entry.get(), "23:")
        _type_string(ctrl, "59", state=0x8)
        self.assertEqual(entry.get(), "23:59")

        # Atalho "9:" -> "09:"
        entry.delete(0, "end")
        _type_string(ctrl, "9:05", state=0x8)
        self.assertEqual(entry.get(), "09:05")

        # Colagem de horário sem dois-pontos
        entry.delete(0, "end")
        self.root.clipboard_clear()
        self.root.clipboard_append("1845")
        ctrl._on_paste()
        self.assertEqual(entry.get(), "18:45")
        ok, hhmm, _ = ctrl.validate(field_name="Horário Teste", allow_empty=False)
        self.assertTrue(ok)
        self.assertEqual(hhmm, "18:45")

        entry.destroy()

    def test_calendar_widget_entry_uses_date_mask(self):
        cal = CalendarWidget(self.root, selected_date_iso="2026-01-10")
        cal.pack()
        self.root.update()

        self.assertTrue(hasattr(cal.entry_date, "_input_mask"))
        self.assertEqual(cal.entry_date._input_mask.kind, "date")

        cal._enter_edit_mode()
        cal.entry_date.delete(0, "end")
        _type_string(cal.entry_date._input_mask, "25122026", state=0x8)
        self.assertEqual(cal.entry_date.get(), "25/12/2026")
        cal._confirm_date_input()
        self.assertEqual(cal.selected_date, "2026-12-25")

        cal.destroy()

    def test_date_quick_shortcuts_resolution_leap_years_and_boundaries(self):
        """Valida cálculo exato dos 7 atalhos (A, O, H, I, F, Q, W), meses e anos bissextos."""
        # Exemplo oficial de referência: 09/12/2026 (maiúsculas e minúsculas)
        ref = datetime.date(2026, 12, 9)
        expected = {
            "A": "10/12/2026",
            "a": "10/12/2026",
            "O": "08/12/2026",
            "o": "08/12/2026",
            "H": "09/12/2026",
            "h": "09/12/2026",
            "I": "01/12/2026",
            "i": "01/12/2026",
            "F": "31/12/2026",
            "f": "31/12/2026",
            "Q": "01/01/2026",
            "q": "01/01/2026",
            "W": "31/12/2026",
            "w": "31/12/2026",
        }
        for key, exp_val in expected.items():
            self.assertEqual(resolve_date_shortcut(key, reference_date=ref), exp_val)

        # Letras que não são atalho retornam None
        for other in ("x", "b", "z", "1", ""):
            self.assertIsNone(resolve_date_shortcut(other, reference_date=ref))

        # Ano bissexto (2024) vs não bissexto (2025)
        self.assertEqual(resolve_date_shortcut("f", datetime.date(2024, 2, 10)), "29/02/2024")
        self.assertEqual(resolve_date_shortcut("a", datetime.date(2024, 2, 28)), "29/02/2024")
        self.assertEqual(resolve_date_shortcut("o", datetime.date(2024, 3, 1)), "29/02/2024")

        self.assertEqual(resolve_date_shortcut("f", datetime.date(2025, 2, 10)), "28/02/2025")
        self.assertEqual(resolve_date_shortcut("a", datetime.date(2025, 2, 28)), "01/03/2025")
        self.assertEqual(resolve_date_shortcut("o", datetime.date(2025, 3, 1)), "28/02/2025")

        # Meses de 30 dias e virada de ano
        self.assertEqual(resolve_date_shortcut("f", datetime.date(2026, 4, 15)), "30/04/2026")
        self.assertEqual(resolve_date_shortcut("a", datetime.date(2026, 12, 31)), "01/01/2027")
        self.assertEqual(resolve_date_shortcut("o", datetime.date(2026, 1, 1)), "31/12/2025")

    def test_date_quick_shortcuts_interactive_editing_and_no_conflicts(self):
        """
        Valida preenchimento via atalhos em CTkEntry com máscara de data:
        - Substitui campo vazio e também campo já preenchido;
        - Permite continuar editando normalmente após o atalho;
        - Não conflita com Ctrl+A / Ctrl+F / Alt;
        - Não atua em campos de horário ou CPF.
        """
        fixed_ref = datetime.date(2026, 12, 9)
        changes = []

        date_entry = ctk.CTkEntry(self.root, placeholder_text=DATE_MASK_PLACEHOLDER)
        date_entry.pack()
        date_ctrl = attach_date_mask(
            date_entry,
            allow_empty=True,
            on_change=changes.append,
            date_reference_provider=lambda: fixed_ref,
        )

        time_entry = ctk.CTkEntry(self.root, placeholder_text=TIME_MASK_PLACEHOLDER)
        time_entry.pack()
        time_ctrl = attach_time_mask(time_entry, allow_empty=True)

        cpf_entry = ctk.CTkEntry(self.root)
        cpf_entry.pack()
        cpf_ctrl = attach_cpf_mask(cpf_entry, allow_empty=True)

        self.root.update()

        # 1. Testa todos os 7 atalhos sequencialmente (mesmo com data já preenchida e NumLock ativo)
        sequence = [
            ("h", "09/12/2026"),
            ("A", "10/12/2026"),
            ("o", "08/12/2026"),
            ("I", "01/12/2026"),
            ("f", "31/12/2026"),
            ("Q", "01/01/2026"),
            ("w", "31/12/2026"),
        ]
        for key, expected in sequence:
            res = _send_key(date_ctrl, char=key, keysym=key, state=0x8)
            self.assertEqual(res, "break")
            self.assertEqual(date_entry.get(), expected)
            self.assertEqual(changes[-1], expected)

        # 2. Permite continuar editando normalmente após preenchimento rápido (31/12/2026 -> 31/12/2027)
        _send_key(date_ctrl, keysym="BackSpace", state=0x8)
        self.assertEqual(date_entry.get(), "31/12/202")
        _send_key(date_ctrl, char="7", keysym="7", state=0x8)
        self.assertEqual(date_entry.get(), "31/12/2027")

        # 3. Não conflita com Ctrl+A, Ctrl+F ou Alt+H (state=0x4 / 0x20000)
        res_ctrl_a = _send_key(date_ctrl, char="\x01", keysym="a", state=0x4)
        self.assertIsNone(res_ctrl_a)
        self.assertEqual(date_entry.get(), "31/12/2027")

        res_ctrl_f = _send_key(date_ctrl, char="\x06", keysym="f", state=0x4)
        self.assertIsNone(res_ctrl_f)
        self.assertEqual(date_entry.get(), "31/12/2027")

        # 4. Atalhos de data NÃO atuam em campos de Horário nem de CPF
        for key in DATE_QUICK_SHORTCUTS:
            _send_key(time_ctrl, char=key, keysym=key, state=0x8)
            _send_key(cpf_ctrl, char=key, keysym=key, state=0x8)
        self.assertEqual(time_entry.get(), "")
        self.assertEqual(cpf_entry.get(), "")

        date_entry.destroy()
        time_entry.destroy()
        cpf_entry.destroy()


class TestInputMasksAcrossViews(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "masks_views_test.db")
        init_db(self.db_path)
        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.user, _ = self.auth_service.create_initial_admin("mask_admin", "Admin Máscaras", "1234")

    def tearDown(self):
        self.temp_dir.cleanup()

    def test_masks_applied_and_validated_in_search_schedules_backup_and_task_form(self):
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.user)
            app.update()

            # 1. SearchView (Data Inicial, Data Final, Data Exata)
            app.navigate_to("search")
            app.update()
            search_view = app.active_view
            for ent in (
                search_view.entry_start_date,
                search_view.entry_end_date,
                search_view.entry_exact_date,
            ):
                self.assertTrue(hasattr(ent, "_input_mask"))
                self.assertEqual(ent._input_mask.kind, "date")
                self.assertEqual(ent.cget("placeholder_text"), DATE_MASK_PLACEHOLDER)

            # Digitação automática sem barras e bloqueio de data inválida
            _type_string(search_view.entry_start_date._input_mask, "31022026", state=0x8)
            self.assertEqual(search_view.entry_start_date.get(), "31/02/2026")
            with patch("views.search_view.show_message") as mock_msg:
                search_view.execute_search()
                mock_msg.assert_called_once()
                self.assertEqual(mock_msg.call_args[0][1], "Data Inválida")

            # Atalhos rápidos de data funcionam em SearchView (substituindo data já preenchida)
            today_str = datetime.date.today().strftime("%d/%m/%Y")
            first_year_str = datetime.date(datetime.date.today().year, 1, 1).strftime("%d/%m/%Y")
            _send_key(search_view.entry_start_date._input_mask, char="h", keysym="h", state=0x8)
            self.assertEqual(search_view.entry_start_date.get(), today_str)
            _send_key(search_view.entry_end_date._input_mask, char="Q", keysym="Q", state=0x8)
            self.assertEqual(search_view.entry_end_date.get(), first_year_str)

            # 2. SchedulesView (Filtros De / Até)
            app.navigate_to("schedules")
            app.update()
            sched_view = app.active_view
            for ent in (sched_view.entry_date_from, sched_view.entry_date_to):
                self.assertTrue(hasattr(ent, "_input_mask"))
                self.assertEqual(ent._input_mask.kind, "date")
                self.assertEqual(ent.cget("placeholder_text"), DATE_MASK_PLACEHOLDER)

            _type_string(sched_view.entry_date_from._input_mask, "31042026", state=0x8)
            self.assertEqual(sched_view.entry_date_from.get(), "31/04/2026")
            with patch("views.schedules_view.show_message") as mock_msg:
                sched_view._on_date_filter_commit(show_error=True)
                mock_msg.assert_called_once()
                self.assertEqual(mock_msg.call_args[0][1], "Data Inválida")

            # 3. BackupView (Data e Horário do Backup Automático)
            app.navigate_to("backup")
            app.update()
            backup_view = app.active_view
            self.assertTrue(hasattr(backup_view.entry_auto_date, "_input_mask"))
            self.assertEqual(backup_view.entry_auto_date._input_mask.kind, "date")
            self.assertTrue(hasattr(backup_view.entry_auto_time, "_input_mask"))
            self.assertEqual(backup_view.entry_auto_time._input_mask.kind, "time")

            backup_view.entry_auto_date.delete(0, "end")
            _type_string(backup_view.entry_auto_date._input_mask, "05122026", state=0x8)
            self.assertEqual(backup_view.entry_auto_date.get(), "05/12/2026")

            backup_view.entry_auto_time.delete(0, "end")
            _type_string(backup_view.entry_auto_time._input_mask, "1845", state=0x8)
            self.assertEqual(backup_view.entry_auto_time.get(), "18:45")

            # Horário incompleto impede salvamento
            backup_view.entry_auto_time.delete(0, "end")
            _type_string(backup_view.entry_auto_time._input_mask, "18", state=0x8)
            with patch("views.backup_view.show_message") as mock_msg:
                backup_view._handle_save_auto_backup_settings()
                mock_msg.assert_called_once()
                self.assertEqual(mock_msg.call_args[0][1], "Horário Inválido")

            # 4. TaskFormDialog (3 campos de data + 4 campos de horário)
            with patch.object(TaskFormDialog, "wait_window", lambda self_dlg, *_a, **_kw: None):
                dlg = TaskFormDialog(app, "Nova Tarefa Teste")
                try:
                    app.update()
                    for d_ent in (dlg.entry_start_date, dlg.entry_due_date, dlg.entry_rem_date):
                        self.assertTrue(hasattr(d_ent, "_input_mask"))
                        self.assertEqual(d_ent._input_mask.kind, "date")
                    for t_ent in (
                        dlg.entry_due_time,
                        dlg.entry_rem_time,
                        dlg.entry_due_day_time,
                        dlg.entry_overdue_time,
                    ):
                        self.assertTrue(hasattr(t_ent, "_input_mask"))
                        self.assertEqual(t_ent._input_mask.kind, "time")

                    # Digitação automática na tarefa
                    dlg.entry_title.insert(0, "Tarefa Mascarada")
                    dlg.entry_due_date.delete(0, "end")
                    _type_string(dlg.entry_due_date._input_mask, "29022025", state=0x8)  # inválido!
                    self.assertEqual(dlg.entry_due_date.get(), "29/02/2025")

                    with patch("views.components.task_dialogs.show_message") as mock_msg:
                        dlg._on_save()
                        mock_msg.assert_called_once()
                        self.assertEqual(mock_msg.call_args[0][1], "Data Inválida")
                        self.assertIsNone(dlg.result)

                    # Corrige data para válida via atalho 'W' (31/12 do ano atual) e depois testa manual
                    _send_key(dlg.entry_start_date._input_mask, char="i", keysym="i", state=0x8)
                    expected_start_month = datetime.date(
                        datetime.date.today().year, datetime.date.today().month, 1
                    ).strftime("%d/%m/%Y")
                    self.assertEqual(dlg.entry_start_date.get(), expected_start_month)

                    dlg.entry_due_date.delete(0, "end")
                    _type_string(dlg.entry_due_date._input_mask, "28022026", state=0x8)
                    self.assertEqual(dlg.entry_due_date.get(), "28/02/2026")

                    dlg.entry_due_time.delete(0, "end")
                    _type_string(dlg.entry_due_time._input_mask, "15", state=0x8)
                    with patch("views.components.task_dialogs.show_message") as mock_msg:
                        dlg._on_save()
                        mock_msg.assert_called_once()
                        self.assertEqual(mock_msg.call_args[0][1], "Horário Inválido")
                        self.assertIsNone(dlg.result)

                    # Corrige horário para completo e salva com sucesso
                    _type_string(dlg.entry_due_time._input_mask, "30", state=0x8)
                    self.assertEqual(dlg.entry_due_time.get(), "15:30")
                    dlg._on_save()
                    self.assertIsNotNone(dlg.result)
                    self.assertEqual(dlg.result["due_date"], "2026-02-28")
                    self.assertEqual(dlg.result["due_time"], "15:30")
                finally:
                    if dlg.winfo_exists():
                        dlg.destroy()
        finally:
            app.destroy()


if __name__ == "__main__":
    unittest.main()
