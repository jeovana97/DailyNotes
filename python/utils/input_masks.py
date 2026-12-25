"""
Utilitário padronizado de máscaras de entrada e validação estrita para campos
de Data (DD/MM/AAAA -> 00/00/0000) e Horário (HH:MM -> 00:00) em CustomTkinter.

Recursos:
- Aplica automaticamente barras (/) e dois-pontos (:) durante a digitação sem
  exigir que o usuário digite separadores manualmente.
- Bloqueia caracteres não numéricos, excesso de dígitos e valores impossíveis
  durante a digitação (ex.: dia > 31, mês > 12, hora > 23, minuto > 59).
- Suporta Backspace/Delete fluidos (sem travar em separadores), edição no meio
  do texto, seleção + substituição e colagem (Ctrl+V) com normalização automática.
- Validação completa de datas reais (incluindo meses de 30 dias e anos bissextos)
  e horários reais (00:00 a 23:59), com feedback visual de borda.
"""

import calendar
import datetime
import os
import re
from typing import Callable, Dict, Optional, Tuple
import customtkinter as ctk

import config


DATE_MASK_PLACEHOLDER = "DD/MM/AAAA"
TIME_MASK_PLACEHOLDER = "HH:MM"
CPF_MASK_PLACEHOLDER = "000.000.000-00"

# Atalhos rápidos centralizados para preenchimento automático em campos de data (DD/MM/AAAA)
DATE_QUICK_SHORTCUTS: Dict[str, str] = {
    "a": "Preencher com a data de amanhã.",
    "o": "Preencher com a data de ontem.",
    "h": "Preencher com a data de hoje.",
    "i": "Preencher com o primeiro dia do mês atual.",
    "f": "Preencher com o último dia do mês atual.",
    "q": "Preencher com o primeiro dia do ano atual (01/01).",
    "w": "Preencher com o último dia do ano atual (31/12).",
}


def resolve_date_shortcut(
    key: str,
    reference_date: Optional[datetime.date] = None,
) -> Optional[str]:
    """
    Resolve um atalho rápido de preenchimento de data ('A', 'O', 'H', 'I', 'F', 'Q', 'W')
    para uma string no formato padronizado DD/MM/AAAA, tomando `reference_date`
    (ou a data atual do computador) como referência.

    Considera automaticamente a quantidade de dias de cada mês (28/29/30/31) e anos bissextos.
    Retorna None caso a tecla não corresponda a um atalho válido.
    """
    if not key:
        return None
    code = key.strip().lower()
    if code not in DATE_QUICK_SHORTCUTS:
        return None

    ref = reference_date if isinstance(reference_date, datetime.date) else datetime.date.today()
    if isinstance(ref, datetime.datetime):
        ref = ref.date()

    if code == "a":
        target = ref + datetime.timedelta(days=1)
    elif code == "o":
        target = ref - datetime.timedelta(days=1)
    elif code == "h":
        target = ref
    elif code == "i":
        target = datetime.date(ref.year, ref.month, 1)
    elif code == "f":
        last_day = calendar.monthrange(ref.year, ref.month)[1]
        target = datetime.date(ref.year, ref.month, last_day)
    elif code == "q":
        target = datetime.date(ref.year, 1, 1)
    elif code == "w":
        target = datetime.date(ref.year, 12, 31)
    else:
        return None

    return target.strftime("%d/%m/%Y")

_CONTROL_KEYSYMS = {
    "Left",
    "Right",
    "Up",
    "Down",
    "Home",
    "End",
    "Tab",
    "ISO_Left_Tab",
    "Return",
    "KP_Enter",
    "Escape",
    "Shift_L",
    "Shift_R",
    "Control_L",
    "Control_R",
    "Alt_L",
    "Alt_R",
    "Caps_Lock",
    "Num_Lock",
    "Insert",
}


# ==============================================================================
# FUNÇÕES PURAS DE FORMATAÇÃO, NORMALIZAÇÃO E VALIDAÇÃO
# ==============================================================================


def extract_digits(value: str, max_len: int) -> str:
    """Extrai apenas dígitos ASCII de uma string, limitado a `max_len`."""
    digits = "".join(ch for ch in (value or "") if ch.isdigit())
    return digits[:max_len]


def format_date_digits(digits: str, trailing_sep: bool = False) -> str:
    """Formata até 8 dígitos na máscara DD/MM/AAAA."""
    d = extract_digits(digits, 8)
    n = len(d)
    if n == 0:
        return ""
    if n <= 2:
        return f"{d}/" if (trailing_sep and n == 2) else d
    if n <= 4:
        base = f"{d[:2]}/{d[2:]}"
        return f"{base}/" if (trailing_sep and n == 4) else base
    return f"{d[:2]}/{d[2:4]}/{d[4:8]}"


def format_time_digits(digits: str, trailing_sep: bool = False) -> str:
    """Formata até 4 dígitos na máscara HH:MM."""
    d = extract_digits(digits, 4)
    n = len(d)
    if n == 0:
        return ""
        
    if n <= 2:
        return f"{d}:" if (trailing_sep and n == 2) else d
    return f"{d[:2]}:{d[2:4]}"


def format_cpf_digits(digits: str, trailing_sep: bool = False) -> str:
    """Formata até 11 dígitos na máscara 000.000.000-00."""
    d = extract_digits(digits, 11)
    n = len(d)
    if n == 0:
        return ""
    if n <= 3:
        return f"{d}." if (trailing_sep and n == 3) else d
    if n <= 6:
        base = f"{d[:3]}.{d[3:]}"
        return f"{base}." if (trailing_sep and n == 6) else base
    if n <= 9:
        base = f"{d[:3]}.{d[3:6]}.{d[6:]}"
        return f"{base}-" if (trailing_sep and n == 9) else base
    return f"{d[:3]}.{d[3:6]}.{d[6:9]}-{d[9:11]}"


def normalize_pasted_cpf(raw: str) -> str:
    """Normaliza texto colado em um campo de CPF para o padrão 000.000.000-00."""
    digits = extract_digits(raw or "", 11)
    return format_cpf_digits(digits, trailing_sep=False)


def validate_cpf_strict(
    value: str,
    allow_empty: bool = False,
    field_name: str = "CPF",
) -> Tuple[bool, str, str]:
    """Valida estritamente um CPF retornando (valido, cpf_formatado, erro)."""
    from utils.validators import format_cpf, validate_cpf

    val = (value or "").strip()
    if not val:
        if allow_empty:
            return True, "", ""
        return False, "", f"Informe o {field_name} no formato 000.000.000-00."

    ok, digits, err = validate_cpf(val)
    if not ok:
        return False, "", err
    return True, format_cpf(digits), ""


def is_plausible_date_prefix(digits: str) -> bool:
    """
    Valida preventivamente os dígitos já informados para uma data DD/MM/AAAA:
    - Dia entre 01 e 31 (D1 em 0..3)
    - Mês entre 01 e 12 (M1 em 0..1)
    - Ano com até 4 dígitos numéricos
    """
    if len(digits) > 8 or not digits.isdigit():
        return False
    if len(digits) >= 1 and int(digits[0]) > 3:
        return False
    if len(digits) >= 2:
        day = int(digits[0:2])
        if day < 1 or day > 31:
            return False
    if len(digits) >= 3 and int(digits[2]) > 1:
        return False
    if len(digits) >= 4:
        month = int(digits[2:4])
        if month < 1 or month > 12:
            return False
    return True


def is_plausible_time_prefix(digits: str) -> bool:
    """
    Valida preventivamente os dígitos já informados para um horário HH:MM:
    - Hora entre 00 e 23 (H1 em 0..2)
    - Minuto entre 00 e 59 (M1 em 0..5)
    """
    if len(digits) > 4 or not digits.isdigit():
        return False
    if len(digits) >= 1 and int(digits[0]) > 2:
        return False
    if len(digits) >= 2:
        hour = int(digits[0:2])
        if hour > 23:
            return False
    if len(digits) >= 3 and int(digits[2]) > 5:
        return False
    if len(digits) >= 4:
        minute = int(digits[2:4])
        if minute > 59:
            return False
    return True


def normalize_pasted_date(raw: str) -> str:
    """
    Normaliza texto colado em um campo de data para DD/MM/AAAA (ou prefixo mascarado):
    - Suporta ISO 'YYYY-MM-DD' -> 'DD/MM/YYYY'
    - Suporta 'D/M/YYYY', 'DD-MM-YYYY', 'DD.MM.YYYY', 'DD MM YYYY' -> 'DD/MM/YYYY'
    - Suporta dígitos puros 'DDMMYYYY' (ou parciais)
    """
    txt = (raw or "").strip()
    if not txt:
        return ""

    # ISO YYYY-MM-DD (eventualmente com hora depois)
    m_iso = re.match(r"^(\d{4})[-/\.](\d{1,2})[-/\.](\d{1,2})\b", txt)
    if m_iso:
        y, m, d = int(m_iso.group(1)), int(m_iso.group(2)), int(m_iso.group(3))
        cand = f"{d:02d}{m:02d}{y:04d}"
        if is_plausible_date_prefix(cand):
            return format_date_digits(cand, trailing_sep=False)

    # BR D/M/YYYY (aceita separadores /, -, ., espaço)
    m_br = re.match(r"^(\d{1,2})[/\-\.\s](\d{1,2})[/\-\.\s](\d{4})\b", txt)
    if m_br:
        d, m, y = int(m_br.group(1)), int(m_br.group(2)), int(m_br.group(3))
        cand = f"{d:02d}{m:02d}{y:04d}"
        if is_plausible_date_prefix(cand):
            return format_date_digits(cand, trailing_sep=False)

    digits = extract_digits(txt, 8)
    # Mantém apenas o maior prefixo plausível para evitar lixo inválido
    accepted = ""
    for ch in digits:
        if is_plausible_date_prefix(accepted + ch):
            accepted += ch
        else:
            break
    return format_date_digits(accepted, trailing_sep=False)


def normalize_pasted_time(raw: str) -> str:
    """
    Normaliza texto colado em um campo de horário para HH:MM (ou prefixo mascarado):
    - Suporta 'H:M', 'HH:MM', 'HH:MM:SS', 'HHhMM' -> 'HH:MM'
    - Suporta dígitos puros 'HHMM' (ou parciais)
    """
    txt = (raw or "").strip()
    if not txt:
        return ""

    m_hm = re.match(r"^(\d{1,2})[:hH](\d{1,2})(?::\d{1,2})?\b", txt)
    if m_hm:
        h, m = int(m_hm.group(1)), int(m_hm.group(2))
        if 0 <= h <= 23 and 0 <= m <= 59:
            return f"{h:02d}:{m:02d}"

    digits = extract_digits(txt, 4)
    accepted = ""
    for ch in digits:
        if is_plausible_time_prefix(accepted + ch):
            accepted += ch
        else:
            break
    return format_time_digits(accepted, trailing_sep=False)


def validate_br_date_strict(
    raw: Optional[str],
    allow_empty: bool = False,
    field_name: str = "Data",
) -> Tuple[bool, str, str]:
    """
    Valida estritamente uma data no formato padronizado DD/MM/AAAA.
    Retorna `(valido, data_iso_ou_vazio, mensagem_erro)`.
    Impede datas incompletas, malformadas ou inexistentes (ex.: 31/02/2026, 29/02/2025).
    """
    val = (raw or "").strip()
    if not val:
        if allow_empty:
            return True, "", ""
        return False, "", f"Informe {field_name} no formato DD/MM/AAAA (ex: 05/12/2026)."

    m = re.fullmatch(r"(\d{2})/(\d{2})/(\d{4})", val)
    if not m:
        return False, "", f"{field_name} inválida ('{val}'). Utilize o formato completo DD/MM/AAAA."

    day, month, year = int(m.group(1)), int(m.group(2)), int(m.group(3))
    try:
        dt = datetime.date(year, month, day)
        return True, dt.isoformat(), ""
    except ValueError:
        return False, "", f"{field_name} inexistente no calendário ('{val}'). Verifique dia, mês e ano."


def validate_hm_time_strict(
    raw: Optional[str],
    allow_empty: bool = False,
    field_name: str = "Horário",
) -> Tuple[bool, str, str]:
    """
    Valida estritamente um horário no formato padronizado HH:MM (00:00 a 23:59).
    Retorna `(valido, horario_hhmm_ou_vazio, mensagem_erro)`.
    """
    val = (raw or "").strip()
    if not val:
        if allow_empty:
            return True, "", ""
        return False, "", f"Informe {field_name} no formato HH:MM (ex: 14:30)."

    m = re.fullmatch(r"(\d{2}):(\d{2})", val)
    if not m:
        return False, "", f"{field_name} inválido ('{val}'). Utilize o formato completo HH:MM."

    hour, minute = int(m.group(1)), int(m.group(2))
    if not (0 <= hour <= 23 and 0 <= minute <= 59):
        return False, "", f"{field_name} fora do intervalo permitido (00:00 a 23:59)."

    return True, f"{hour:02d}:{minute:02d}", ""


# ==============================================================================
# CONTROLADOR DE MÁSCARA INTERATIVA PARA CTkEntry
# ==============================================================================


class MaskedEntryController:
    """
    Aplica máscara automática de digitação, colagem e feedback visual de validação
    a um widget `ctk.CTkEntry` preservando o comportamento nativo do placeholder.
    """

    def __init__(
        self,
        entry: ctk.CTkEntry,
        kind: str,
        allow_empty: bool = True,
        on_change: Optional[Callable[[str], None]] = None,
        date_reference_provider: Optional[Callable[[], datetime.date]] = None,
    ):
        if kind not in ("date", "time", "cpf"):
            raise ValueError(f"Tipo de máscara inválido: {kind}")

        self.entry = entry
        self.kind = kind
        self.allow_empty = allow_empty
        self.on_change = on_change
        self.date_reference_provider = date_reference_provider
        if kind == "date":
            self.max_digits = 8
            self.separator = "/"
            self.separators = ("/",)
            self.sep_positions = (2, 4)
        elif kind == "time":
            self.max_digits = 4
            self.separator = ":"
            self.separators = (":",)
            self.sep_positions = (2,)
        else:
            self.max_digits = 11
            self.separator = "."
            self.separators = (".", "-")
            self.sep_positions = (3, 6, 9)

        # Salva estilo original de borda para restaurar quando válido
        try:
            self._normal_border_color = entry.cget("border_color")
        except Exception:
            self._normal_border_color = config.COLORS["border_dark"]
        try:
            self._normal_border_width = entry.cget("border_width")
        except Exception:
            self._normal_border_width = 1

        self._inner = getattr(entry, "_entry", entry)
        self._bind_events()

    def _bind_events(self):
        self._inner.bind("<KeyPress>", self._on_key_press, add="+")
        self._inner.bind("<<Paste>>", self._on_paste, add="+")
        self._inner.bind("<FocusOut>", self._on_focus_out, add="+")
        self._inner.bind("<FocusIn>", self._on_focus_in, add="+")

    def _is_placeholder_active(self) -> bool:
        return bool(getattr(self.entry, "_placeholder_text_active", False))

    def _deactivate_placeholder_if_needed(self):
        if self._is_placeholder_active():
            deact = getattr(self.entry, "_deactivate_placeholder", None)
            if callable(deact):
                try:
                    deact()
                except Exception:
                    pass

    def _get_real_text(self) -> str:
        if self._is_placeholder_active():
            return ""
        try:
            return self._inner.get()
        except Exception:
            return self.entry.get()

    def _set_text_and_cursor(self, new_text: str, cursor_pos: int):
        self._deactivate_placeholder_if_needed()
        self._inner.delete(0, "end")
        if new_text:
            self._inner.insert(0, new_text)
        cursor_pos = max(0, min(cursor_pos, len(new_text)))
        self._inner.icursor(cursor_pos)
        self._inner.selection_clear()
        self.update_visual_state(on_blur=False)
        if self.on_change is not None:
            try:
                self.on_change(new_text)
            except Exception:
                pass

    def _get_selection_or_cursor(self, text: str) -> Tuple[int, int, bool]:
        try:
            if self._inner.selection_present():
                s0 = int(self._inner.index("sel.first"))
                s1 = int(self._inner.index("sel.last"))
                return min(s0, s1), max(s0, s1), True
        except Exception:
            pass
        try:
            pos = int(self._inner.index("insert"))
        except Exception:
            pos = len(text)
        pos = max(0, min(pos, len(text)))
        return pos, pos, False

    def _digit_index_to_cursor(self, digit_count: int, formatted_text: str) -> int:
        """Converte a contagem de dígitos à esquerda do cursor na posição de caractere exata."""
        if digit_count <= 0:
            return 0
        seen = 0
        for idx, ch in enumerate(formatted_text):
            if ch.isdigit():
                seen += 1
                if seen == digit_count:
                    pos = idx + 1
                    # Se logo após o dígito digitado há um separador automático, avança além dele
                    if pos < len(formatted_text) and formatted_text[pos] in self.separators:
                        return pos + 1
                    return pos
        return len(formatted_text)

    def _format_digits(self, digits: str, trailing_sep: bool = False) -> str:
        if self.kind == "date":
            return format_date_digits(digits, trailing_sep=trailing_sep)
        if self.kind == "time":
            return format_time_digits(digits, trailing_sep=trailing_sep)
        return format_cpf_digits(digits, trailing_sep=trailing_sep)

    def _is_plausible_prefix(self, digits: str) -> bool:
        if self.kind == "date":
            return is_plausible_date_prefix(digits)
        if self.kind == "time":
            return is_plausible_time_prefix(digits)
        return len(digits) <= 11 and digits.isdigit()

    def _normalize_pasted(self, raw: str) -> str:
        if self.kind == "date":
            return normalize_pasted_date(raw)
        if self.kind == "time":
            return normalize_pasted_time(raw)
        return normalize_pasted_cpf(raw)

    def _on_key_press(self, event):
        keysym = getattr(event, "keysym", "") or ""
        char = getattr(event, "char", "") or ""
        state = getattr(event, "state", 0) or 0

        # Permite atalhos com Control/Alt (Ctrl+C, Ctrl+A, Ctrl+X, Alt+F4, etc.)
        # No Windows Tk, 0x8 é NumLock (não Alt); o bit de Alt no Windows é 0x20000.
        ctrl_pressed = bool(state & 0x4)
        alt_pressed = bool(state & 0x20000) if os.name == "nt" else bool(state & 0x8)
        if ctrl_pressed:
            if keysym.lower() == "v":
                return self._on_paste()
            if keysym.lower() == "x":
                self.entry.after_idle(self._reformat_after_cut)
            return None
        if alt_pressed:
            return None

        if keysym in _CONTROL_KEYSYMS:
            return None

        # Ignora edições se o campo estiver desabilitado ou somente leitura
        try:
            if str(self._inner.cget("state")) in ("disabled", "readonly"):
                return None
        except Exception:
            pass

        # --- Atalhos rápidos de preenchimento de data (A, O, H, I, F, Q, W) ---
        # Executados somente em campos de data, sem modificadores Ctrl/Alt, aceitando
        # maiúsculas/minúsculas e substituindo inclusive datas já preenchidas.
        if self.kind == "date":
            shortcut_key = ""
            if len(char) == 1 and char.isalpha():
                shortcut_key = char.lower()
            elif not char and len(keysym) == 1 and keysym.isalpha():
                shortcut_key = keysym.lower()
            if shortcut_key in DATE_QUICK_SHORTCUTS:
                ref_date = None
                if self.date_reference_provider is not None:
                    try:
                        ref_date = self.date_reference_provider()
                    except Exception:
                        ref_date = None
                resolved = resolve_date_shortcut(shortcut_key, reference_date=ref_date)
                if resolved:
                    self._set_text_and_cursor(resolved, len(resolved))
                    return "break"

        text = self._get_real_text()
        sel_start, sel_end, has_sel = self._get_selection_or_cursor(text)

        # --- BackSpace ---
        if keysym == "BackSpace":
            if has_sel:
                prefix_digits = extract_digits(text[:sel_start], self.max_digits)
                suffix_digits = extract_digits(text[sel_end:], self.max_digits)
                new_digits = (prefix_digits + suffix_digits)[: self.max_digits]
                formatted = self._format_digits(new_digits, trailing_sep=False)
                new_cur = self._digit_index_to_cursor(len(prefix_digits), formatted)
                # Não pular separador ao apagar se o cursor ficou exatamente antes dele
                if new_cur > 0 and new_cur <= len(formatted) and formatted[new_cur - 1] in self.separators:
                    new_cur -= 1
                self._set_text_and_cursor(formatted, new_cur)
                return "break"

            if sel_start == 0:
                return "break"

            digits_before = extract_digits(text[:sel_start], self.max_digits)
            digits_after = extract_digits(text[sel_start:], self.max_digits)
            if not digits_before:
                self._set_text_and_cursor(self._format_digits(digits_after, trailing_sep=False), 0)
                return "break"

            # Remove exatamente 1 dígito real à esquerda (mesmo que o caractere anterior seja separador)
            new_before = digits_before[:-1]
            new_digits = (new_before + digits_after)[: self.max_digits]
            formatted = self._format_digits(new_digits, trailing_sep=False)
            new_cur = self._digit_index_to_cursor(len(new_before), formatted)
            if new_cur > 0 and new_cur <= len(formatted) and formatted[new_cur - 1] in self.separators:
                new_cur -= 1
            self._set_text_and_cursor(formatted, new_cur)
            return "break"

        # --- Delete ---
        if keysym == "Delete":
            if has_sel:
                prefix_digits = extract_digits(text[:sel_start], self.max_digits)
                suffix_digits = extract_digits(text[sel_end:], self.max_digits)
                new_digits = (prefix_digits + suffix_digits)[: self.max_digits]
                formatted = self._format_digits(new_digits, trailing_sep=False)
                new_cur = self._digit_index_to_cursor(len(prefix_digits), formatted)
                if new_cur > 0 and new_cur <= len(formatted) and formatted[new_cur - 1] in self.separators:
                    new_cur -= 1
                self._set_text_and_cursor(formatted, new_cur)
                return "break"

            digits_before = extract_digits(text[:sel_start], self.max_digits)
            digits_after = extract_digits(text[sel_start:], self.max_digits)
            if not digits_after:
                return "break"

            new_after = digits_after[1:]
            new_digits = (digits_before + new_after)[: self.max_digits]
            formatted = self._format_digits(new_digits, trailing_sep=False)
            new_cur = self._digit_index_to_cursor(len(digits_before), formatted)
            self._set_text_and_cursor(formatted, new_cur)
            return "break"

        # --- Separador digitado manualmente (/, :, . ou -) ---
        if char in self.separators:
            # Permite atalho natural para data/hora; para CPF apenas ignora sem duplicar separador
            if self.kind != "cpf" and not has_sel and sel_start == len(text):
                digits = extract_digits(text, self.max_digits)
                if self.kind == "date":
                    if len(digits) == 1 and digits != "0":
                        padded = "0" + digits
                        if self._is_plausible_prefix(padded):
                            formatted = self._format_digits(padded, trailing_sep=True)
                            self._set_text_and_cursor(formatted, len(formatted))
                            return "break"
                    elif len(digits) == 3 and digits[2] != "0":
                        padded = digits[:2] + "0" + digits[2]
                        if self._is_plausible_prefix(padded):
                            formatted = self._format_digits(padded, trailing_sep=True)
                            self._set_text_and_cursor(formatted, len(formatted))
                            return "break"
                elif self.kind == "time":
                    if len(digits) == 1:
                        padded = "0" + digits
                        if self._is_plausible_prefix(padded):
                            formatted = self._format_digits(padded, trailing_sep=True)
                            self._set_text_and_cursor(formatted, len(formatted))
                            return "break"
            # Caso contrário, apenas ignora sem duplicar separador
            return "break"

        # --- Dígito numérico 0-9 ---
        if len(char) == 1 and char.isdigit():
            prefix_digits = extract_digits(text[:sel_start], self.max_digits)
            suffix_digits = extract_digits(text[sel_end:], self.max_digits)
            at_end = len(suffix_digits) == 0

            # Auto-preenchimento inteligente com zero à esquerda ao digitar no final:
            # - Data: dia iniciando em 4..9 -> 04/..09/; mês iniciando em 2..9 -> 02/..09/
            # - Horário: hora iniciando em 3..9 -> 03:..09:
            inserted_digits = char
            if at_end:
                if self.kind == "date":
                    if len(prefix_digits) == 0 and int(char) > 3:
                        inserted_digits = "0" + char
                    elif len(prefix_digits) == 2 and int(char) > 1:
                        inserted_digits = "0" + char
                elif self.kind == "time":
                    if len(prefix_digits) == 0 and int(char) > 2:
                        inserted_digits = "0" + char

            candidate_digits = prefix_digits + inserted_digits + suffix_digits

            if len(candidate_digits) > self.max_digits:
                return "break"
            if not self._is_plausible_prefix(candidate_digits):
                self._flash_invalid_border()
                return "break"

            formatted = self._format_digits(candidate_digits, trailing_sep=at_end)
            new_cur = self._digit_index_to_cursor(
                len(prefix_digits) + len(inserted_digits), formatted
            )
            self._set_text_and_cursor(formatted, new_cur)
            return "break"

        # Bloqueia qualquer outro caractere não numérico (letras, pontuação, espaços)
        if char:
            return "break"
        return None

    def _on_paste(self, _event=None):
        try:
            clip = self.entry.clipboard_get()
        except Exception:
            return "break"

        text = self._get_real_text()
        sel_start, sel_end, has_sel = self._get_selection_or_cursor(text)

        if has_sel or not text:
            # Se campo vazio ou tudo selecionado, normaliza o texto colado inteiro diretamente
            if not text or (sel_start == 0 and sel_end == len(text)):
                formatted = self._normalize_pasted(clip)
                self._set_text_and_cursor(formatted, len(formatted))
                return "break"

        pasted_norm = self._normalize_pasted(clip)
        pasted_digits = extract_digits(pasted_norm, self.max_digits)
        prefix_digits = extract_digits(text[:sel_start], self.max_digits)
        suffix_digits = extract_digits(text[sel_end:], self.max_digits)
        combined = (prefix_digits + pasted_digits + suffix_digits)[: self.max_digits]

        accepted = ""
        for ch in combined:
            if self._is_plausible_prefix(accepted + ch):
                accepted += ch
            else:
                break

        formatted = self._format_digits(accepted, trailing_sep=False)
        new_cur = self._digit_index_to_cursor(min(len(prefix_digits) + len(pasted_digits), len(accepted)), formatted)
        self._set_text_and_cursor(formatted, new_cur)
        return "break"

    def _reformat_after_cut(self):
        try:
            if not self.entry.winfo_exists():
                return
            text = self._get_real_text()
            digits = extract_digits(text, self.max_digits)
            formatted = self._format_digits(digits, trailing_sep=False)
            if formatted != text:
                self._set_text_and_cursor(formatted, len(formatted))
            else:
                self.update_visual_state(on_blur=False)
        except Exception:
            pass

    def _on_focus_in(self, _event=None):
        self.update_visual_state(on_blur=False)

    def _on_focus_out(self, _event=None):
        self.update_visual_state(on_blur=True)

    def _flash_invalid_border(self):
        try:
            if not self.entry.winfo_exists():
                return
            self.entry.configure(border_color=config.COLORS["danger"])
            self.entry.after(
                350,
                lambda: self.update_visual_state(on_blur=False)
                if self.entry.winfo_exists()
                else None,
            )
        except Exception:
            pass

    def set_error_state(self, is_error: bool):
        try:
            if not self.entry.winfo_exists():
                return
            if is_error:
                self.entry.configure(border_color=config.COLORS["danger"])
            else:
                self.entry.configure(border_color=self._normal_border_color)
        except Exception:
            pass

    def validate(self, field_name: Optional[str] = None, allow_empty: Optional[bool] = None) -> Tuple[bool, str, str]:
        """Executa a validação estrita do valor atual e atualiza a borda do campo."""
        raw = self.entry.get().strip()
        eff_allow_empty = self.allow_empty if allow_empty is None else allow_empty
        if self.kind == "date":
            ok, val, err = validate_br_date_strict(
                raw,
                allow_empty=eff_allow_empty,
                field_name=field_name or "Data",
            )
        elif self.kind == "time":
            ok, val, err = validate_hm_time_strict(
                raw,
                allow_empty=eff_allow_empty,
                field_name=field_name or "Horário",
            )
        else:
            ok, val, err = validate_cpf_strict(
                raw,
                allow_empty=eff_allow_empty,
                field_name=field_name or "CPF",
            )
        self.set_error_state(not ok)
        return ok, val, err

    def update_visual_state(self, on_blur: bool = False):
        """Atualiza o destaque visual de borda conforme o estado de preenchimento/validade."""
        try:
            if not self.entry.winfo_exists():
                return
            raw = self._get_real_text().strip()
            if not raw:
                self.set_error_state(False)
                return

            full_len = 10 if self.kind == "date" else (5 if self.kind == "time" else 14)
            if len(raw) >= full_len or on_blur:
                if self.kind == "date":
                    ok, _, _ = validate_br_date_strict(raw, allow_empty=True)
                elif self.kind == "time":
                    ok, _, _ = validate_hm_time_strict(raw, allow_empty=True)
                else:
                    ok, _, _ = validate_cpf_strict(raw, allow_empty=True)
                self.set_error_state(not ok)
            else:
                self.set_error_state(False)
        except Exception:
            pass


def attach_date_mask(
    entry: ctk.CTkEntry,
    allow_empty: bool = True,
    on_change: Optional[Callable[[str], None]] = None,
    date_reference_provider: Optional[Callable[[], datetime.date]] = None,
) -> MaskedEntryController:
    """Aplica a máscara padronizada 00/00/0000 (DD/MM/AAAA) e atalhos rápidos de data a um CTkEntry."""
    ctrl = MaskedEntryController(
        entry,
        kind="date",
        allow_empty=allow_empty,
        on_change=on_change,
        date_reference_provider=date_reference_provider,
    )
    entry._input_mask = ctrl
    return ctrl


def attach_time_mask(
    entry: ctk.CTkEntry,
    allow_empty: bool = True,
    on_change: Optional[Callable[[str], None]] = None,
) -> MaskedEntryController:
    """Aplica a máscara padronizada 00:00 (HH:MM) a um CTkEntry."""
    ctrl = MaskedEntryController(entry, kind="time", allow_empty=allow_empty, on_change=on_change)
    entry._input_mask = ctrl
    return ctrl


def attach_cpf_mask(
    entry: ctk.CTkEntry,
    allow_empty: bool = False,
    on_change: Optional[Callable[[str], None]] = None,
) -> MaskedEntryController:
    """Aplica a máscara padronizada 000.000.000-00 (CPF) a um CTkEntry."""
    ctrl = MaskedEntryController(entry, kind="cpf", allow_empty=allow_empty, on_change=on_change)
    entry._input_mask = ctrl
    return ctrl
