import re
from typing import Tuple
from .date_utils import parse_date_input


def validate_username(username: str) -> Tuple[bool, str]:
    """
    Valida o nome de usuário para login.
    Regras:
    - Pelo menos 3 caracteres
    - Apenas letras, números, pontos e underlines
    """
    if not username or not username.strip():
        return False, "O nome de usuário não pode estar em branco."

    username = username.strip()
    if len(username) < 3:
        return False, "O nome de usuário deve conter no mínimo 3 caracteres."

    if not re.match(r"^[a-zA-Z0-9_\.]+$", username):
        return False, "O usuário deve conter apenas letras, números, ponto (.) ou sublinhado (_)."

    return True, ""


def validate_password(password: str) -> Tuple[bool, str]:
    """
    Valida a senha do usuário.
    Regras:
    - No mínimo 4 caracteres
    """
    if not password:
        return False, "A senha não pode estar em branco."

    if len(password) < 4:
        return False, "A senha deve conter pelo menos 4 caracteres."

    return True, ""


def validate_date(date_str: str) -> Tuple[bool, str]:
    """
    Valida se uma data inserida pelo usuário é válida (DD/MM/AAAA ou YYYY-MM-DD).
    """
    if not date_str or not date_str.strip():
        return False, "A data não pode estar vazia."

    iso = parse_date_input(date_str)
    if not iso:
        return False, "Data inválida. Utilize o formato DD/MM/AAAA (ex: 27/10/2026)."

    return True, ""


def validate_time(time_str: str) -> Tuple[bool, str]:
    """
    Valida se um horário inserido pelo usuário é válido no padrão HH:MM (00:00 a 23:59).
    """
    if not time_str or not time_str.strip():
        return False, "O horário não pode estar vazio."

    match = re.fullmatch(r"(\d{2}):(\d{2})", time_str.strip())
    if not match:
        return False, "Horário inválido. Utilize o formato HH:MM (ex: 14:30)."

    h, m = int(match.group(1)), int(match.group(2))
    if not (0 <= h <= 23 and 0 <= m <= 59):
        return False, "Horário fora do intervalo permitido (00:00 a 23:59)."

    return True, ""


def normalize_cpf(raw_cpf: str) -> str:
    """Extrai apenas os dígitos numéricos de um CPF."""
    return "".join(ch for ch in (raw_cpf or "") if ch.isdigit())


def format_cpf(raw_cpf: str) -> str:
    """Formata uma sequência numérica de CPF no padrão 000.000.000-00."""
    digits = normalize_cpf(raw_cpf)[:11]
    n = len(digits)
    if n == 0:
        return ""
    if n <= 3:
        return digits
    if n <= 6:
        return f"{digits[:3]}.{digits[3:]}"
    if n <= 9:
        return f"{digits[:3]}.{digits[3:6]}.{digits[6:]}"
    return f"{digits[:3]}.{digits[3:6]}.{digits[6:9]}-{digits[9:11]}"


def mask_cpf_display(last2_or_raw: str) -> str:
    """Retorna exibição mascarada do CPF (ex.: •••.•••.•••-09) para privacidade na UI."""
    digits = normalize_cpf(last2_or_raw)
    if len(digits) == 11:
        return f"•••.•••.•••-{digits[-2:]}"
    if len(digits) == 2:
        return f"•••.•••.•••-{digits}"
    return ""


def validate_cpf(raw_cpf: str) -> Tuple[bool, str, str]:
    """
    Valida rigorosamente um CPF brasileiro:
    - Obrigatório (não vazio)
    - Exatamente 11 dígitos numéricos
    - Rejeita sequências com todos os dígitos iguais (ex.: 111.111.111-11)
    - Valida os dois dígitos verificadores oficiais (módulo 11)

    Retorna (valido, cpf_11_digitos, mensagem_erro).
    """
    if not raw_cpf or not str(raw_cpf).strip():
        return False, "", "Informe o CPF."

    # Rejeita caracteres inesperados além de dígitos, pontos, hífen e espaços
    cleaned_raw = str(raw_cpf).strip()
    if re.search(r"[^\d.\-\s]", cleaned_raw):
        return False, "", "CPF inválido. Utilize apenas números no formato 000.000.000-00."

    digits = normalize_cpf(cleaned_raw)
    if len(digits) != 11:
        return False, "", "CPF inválido. Informe os 11 dígitos no formato 000.000.000-00."

    if len(set(digits)) == 1:
        return False, "", "CPF inválido. Informe um número de CPF válido."

    # Cálculo do 1º dígito verificador
    sum1 = sum(int(digits[i]) * (10 - i) for i in range(9))
    rem1 = (sum1 * 10) % 11
    dv1 = 0 if rem1 == 10 else rem1
    if dv1 != int(digits[9]):
        return False, "", "CPF inválido. Verifique os números informados."

    # Cálculo do 2º dígito verificador
    sum2 = sum(int(digits[i]) * (11 - i) for i in range(10))
    rem2 = (sum2 * 10) % 11
    dv2 = 0 if rem2 == 10 else rem2
    if dv2 != int(digits[10]):
        return False, "", "CPF inválido. Verifique os números informados."

    return True, digits, ""
