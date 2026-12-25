import os
import base64
import ctypes
import hashlib
import hmac
import binascii
import logging
import secrets
import time
from typing import Dict, Optional, List, Tuple
from database.connection import get_db, get_connection
from database.schema import (
    CREATE_LOGIN_CREDENTIALS_TABLE,
    CREATE_PASSWORD_RECOVERY_ATTEMPTS_TABLE,
    CREATE_USERS_INDEXES,
)
from models.user import User
from utils.date_utils import get_current_timestamp
from utils.validators import validate_username, validate_password, validate_cpf, normalize_cpf

logger = logging.getLogger(__name__)

_DPAPI_ENTROPY = b"DailyNotes::LoginCredentials::v1"
_CPF_LOOKUP_KEY = b"DailyNotes::CPF::LookupDigest::v1"
_CRYPTPROTECT_UI_FORBIDDEN = 0x1
_GENERIC_RECOVERY_ERROR = (
    "Os dados informados não foram validados. "
    "Verifique o usuário e o CPF cadastrados e tente novamente."
)
_DUMMY_CPF_HASH_CACHE: Optional[str] = None


def _dpapi_protect(raw_bytes: bytes) -> Optional[bytes]:
    """Protege bytes usando Windows DPAPI (vinculado ao usuário atual do Windows)."""
    if os.name != "nt":
        return None
    try:
        from ctypes import wintypes

        class DATA_BLOB(ctypes.Structure):
            _fields_ = [
                ("cbData", wintypes.DWORD),
                ("pbData", ctypes.POINTER(ctypes.c_char)),
            ]

        crypt32 = ctypes.windll.crypt32
        kernel32 = ctypes.windll.kernel32

        crypt32.CryptProtectData.argtypes = [
            ctypes.POINTER(DATA_BLOB),
            wintypes.LPCWSTR,
            ctypes.POINTER(DATA_BLOB),
            ctypes.c_void_p,
            ctypes.c_void_p,
            wintypes.DWORD,
            ctypes.POINTER(DATA_BLOB),
        ]
        crypt32.CryptProtectData.restype = wintypes.BOOL

        kernel32.LocalFree.argtypes = [ctypes.c_void_p]
        kernel32.LocalFree.restype = ctypes.c_void_p

        in_buf = ctypes.create_string_buffer(raw_bytes, len(raw_bytes))
        blob_in = DATA_BLOB(len(raw_bytes), in_buf)

        ent_buf = ctypes.create_string_buffer(_DPAPI_ENTROPY, len(_DPAPI_ENTROPY))
        blob_entropy = DATA_BLOB(len(_DPAPI_ENTROPY), ent_buf)

        blob_out = DATA_BLOB()
        ok = crypt32.CryptProtectData(
            ctypes.byref(blob_in),
            "DailyNotesLogin",
            ctypes.byref(blob_entropy),
            None,
            None,
            _CRYPTPROTECT_UI_FORBIDDEN,
            ctypes.byref(blob_out),
        )
        if not ok:
            return None
        try:
            return ctypes.string_at(blob_out.pbData, blob_out.cbData)
        finally:
            if blob_out.pbData:
                kernel32.LocalFree(ctypes.cast(blob_out.pbData, ctypes.c_void_p))
    except Exception as e:
        logger.debug("DPAPI CryptProtectData indisponível: %s", e)
        return None


def _dpapi_unprotect(enc_bytes: bytes) -> Optional[bytes]:
    """Descriptografa bytes protegidos via Windows DPAPI."""
    if os.name != "nt":
        return None
    try:
        from ctypes import wintypes

        class DATA_BLOB(ctypes.Structure):
            _fields_ = [
                ("cbData", wintypes.DWORD),
                ("pbData", ctypes.POINTER(ctypes.c_char)),
            ]

        crypt32 = ctypes.windll.crypt32
        kernel32 = ctypes.windll.kernel32

        crypt32.CryptUnprotectData.argtypes = [
            ctypes.POINTER(DATA_BLOB),
            ctypes.POINTER(wintypes.LPWSTR),
            ctypes.POINTER(DATA_BLOB),
            ctypes.c_void_p,
            ctypes.c_void_p,
            wintypes.DWORD,
            ctypes.POINTER(DATA_BLOB),
        ]
        crypt32.CryptUnprotectData.restype = wintypes.BOOL

        kernel32.LocalFree.argtypes = [ctypes.c_void_p]
        kernel32.LocalFree.restype = ctypes.c_void_p

        in_buf = ctypes.create_string_buffer(enc_bytes, len(enc_bytes))
        blob_in = DATA_BLOB(len(enc_bytes), in_buf)

        ent_buf = ctypes.create_string_buffer(_DPAPI_ENTROPY, len(_DPAPI_ENTROPY))
        blob_entropy = DATA_BLOB(len(_DPAPI_ENTROPY), ent_buf)

        blob_out = DATA_BLOB()
        ok = crypt32.CryptUnprotectData(
            ctypes.byref(blob_in),
            None,
            ctypes.byref(blob_entropy),
            None,
            None,
            _CRYPTPROTECT_UI_FORBIDDEN,
            ctypes.byref(blob_out),
        )
        if not ok:
            return None
        try:
            return ctypes.string_at(blob_out.pbData, blob_out.cbData)
        finally:
            if blob_out.pbData:
                kernel32.LocalFree(ctypes.cast(blob_out.pbData, ctypes.c_void_p))
    except Exception as e:
        logger.debug("DPAPI CryptUnprotectData falhou: %s", e)
        return None


def protect_saved_password(password: str) -> str:
    """Protege a senha para armazenamento local opcional (DPAPI no Windows)."""
    if not password:
        return ""
    raw = password.encode("utf-8")
    protected = _dpapi_protect(raw)
    if protected is not None:
        return "dpapi:" + base64.b64encode(protected).decode("ascii")
    return "b64:" + base64.b64encode(raw).decode("ascii")


def unprotect_saved_password(protected_value: str) -> Optional[str]:
    """Recupera a senha localmente protegida ou retorna None em caso de erro."""
    if not protected_value:
        return None
    try:
        if protected_value.startswith("dpapi:"):
            enc_bytes = base64.b64decode(protected_value[6:].encode("ascii"))
            raw = _dpapi_unprotect(enc_bytes)
            return raw.decode("utf-8") if raw is not None else None
        if protected_value.startswith("b64:"):
            raw = base64.b64decode(protected_value[4:].encode("ascii"))
            return raw.decode("utf-8")
    except Exception:
        return None
    return None

# Tenta carregar Argon2id; caso não esteja disponível, usa PBKDF2 com salt aleatório
try:
    from argon2 import PasswordHasher
    from argon2.exceptions import VerifyMismatchError, VerificationError
    _argon2_hasher = PasswordHasher(
        time_cost=2,
        memory_cost=65536,
        parallelism=1,
        hash_len=32
    )
    HAS_ARGON2 = True
except ImportError:
    HAS_ARGON2 = False
    logger.info("argon2-cffi não encontrado. Utilizando PBKDF2-HMAC-SHA256 como fallback.")


def hash_password(password: str) -> str:
    """
    Gera um hash seguro para a senha utilizando Argon2id (ou PBKDF2 se Argon2 indisponível).
    Nunca armazena senhas em texto puro.
    """
    if HAS_ARGON2:
        return _argon2_hasher.hash(password)
    else:
        # PBKDF2 com SHA256 e 100.000 iterações
        salt = os.urandom(16)
        iterations = 100000
        key = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, iterations)
        salt_hex = binascii.hexlify(salt).decode("ascii")
        key_hex = binascii.hexlify(key).decode("ascii")
        return f"pbkdf2$sha256${iterations}${salt_hex}${key_hex}"


def verify_password(password: str, hashed_password: str) -> bool:
    """
    Verifica se a senha fornecida corresponde ao hash armazenado.
    Suporta tanto Argon2id quanto PBKDF2.
    """
    if not hashed_password or not password:
        return False

    if hashed_password.startswith("$argon2"):
        if HAS_ARGON2:
            try:
                return _argon2_hasher.verify(hashed_password, password)
            except (VerifyMismatchError, VerificationError):
                return False
        else:
            logger.error("Hash Argon2 detectado, mas a biblioteca argon2-cffi não está instalada.")
            return False

    elif hashed_password.startswith("pbkdf2$"):
        parts = hashed_password.split("$")
        if len(parts) == 5:
            _, algo, iterations, salt_hex, key_hex = parts
            salt = binascii.unhexlify(salt_hex)
            expected_key = binascii.unhexlify(key_hex)
            actual_key = hashlib.pbkdf2_hmac(
                algo, password.encode("utf-8"), salt, int(iterations)
            )
            return hashlib.compare_digest(actual_key, expected_key)

    return False


def compute_cpf_lookup_digest(cpf_digits: str) -> str:
    """
    Calcula um digest determinístico HMAC-SHA256 dos 11 dígitos do CPF para controle
    de unicidade no banco sem expor o CPF em texto puro.
    """
    return hmac.new(
        _CPF_LOOKUP_KEY,
        (cpf_digits or "").encode("ascii"),
        hashlib.sha256,
    ).hexdigest()


def hash_cpf(cpf_digits: str) -> str:
    """Gera hash seguro com salt aleatório (Argon2id/PBKDF2) para validação do CPF."""
    return hash_password(f"cpf::{cpf_digits}")


def verify_cpf(cpf_digits: str, stored_cpf_hash: str) -> bool:
    """Valida os 11 dígitos do CPF contra o hash seguro armazenado."""
    if not cpf_digits or not stored_cpf_hash:
        return False
    return verify_password(f"cpf::{cpf_digits}", stored_cpf_hash)


def _get_dummy_cpf_hash() -> str:
    """Retorna hash sintético usado para equalizar o tempo de resposta em consultas sem correspondência."""
    global _DUMMY_CPF_HASH_CACHE
    if _DUMMY_CPF_HASH_CACHE is None:
        _DUMMY_CPF_HASH_CACHE = hash_cpf("00000000000")
    return _DUMMY_CPF_HASH_CACHE


def _format_lockout_duration(seconds: int) -> str:
    secs = max(1, int(seconds))
    if secs < 60:
        return f"{secs} segundo{'s' if secs != 1 else ''}"
    mins = (secs + 59) // 60
    return f"{mins} minuto{'s' if mins != 1 else ''}"


class AuthenticationService:
    # Chave provisória permitida APENAS para contas de Administrador legadas ativas sem CPF
    # cadastrado, exigindo obrigatoriamente o cadastro de um CPF real válido antes de redefinir a senha.
    LEGACY_NO_CPF_RECOVERY_KEY = "11111111111"

    # Política de proteção contra força bruta na recuperação de senha por CPF
    RECOVERY_MAX_ATTEMPTS_PER_USER = 5
    RECOVERY_MAX_ATTEMPTS_GLOBAL = 8
    RECOVERY_WINDOW_SECONDS = 900       # 15 minutos
    RECOVERY_BASE_LOCKOUT_SECONDS = 300 # 5 minutos iniciais (dobra a cada bloqueio consecutivo)
    RECOVERY_MAX_LOCKOUT_SECONDS = 1800 # Máximo 30 minutos
    RECOVERY_TOKEN_TTL_SECONDS = 300    # Token efêmero válido por 5 minutos

    def __init__(self, db_path: Optional[str] = None):
        self.db_path = db_path
        # Tokens efêmeros de uso único em memória: token -> {user_id, username, expires_at}
        self._recovery_tokens: Dict[str, Dict[str, object]] = {}

    def _ensure_cpf_and_recovery_schema(self, conn) -> None:
        """Garante colunas de CPF e tabela de rate limiting mesmo em bancos antigos."""
        try:
            cursor = conn.execute("PRAGMA table_info(users)")
            cols = {row["name"] for row in cursor.fetchall()}
            if "cpf_hash" not in cols:
                conn.execute("ALTER TABLE users ADD COLUMN cpf_hash TEXT DEFAULT NULL")
            if "cpf_lookup_digest" not in cols:
                conn.execute("ALTER TABLE users ADD COLUMN cpf_lookup_digest TEXT DEFAULT NULL")
            if "cpf_last2" not in cols:
                conn.execute("ALTER TABLE users ADD COLUMN cpf_last2 TEXT NOT NULL DEFAULT ''")
            for stmt in CREATE_USERS_INDEXES.strip().split(";"):
                s = stmt.strip()
                if s:
                    conn.execute(s)
            conn.execute(CREATE_PASSWORD_RECOVERY_ATTEMPTS_TABLE)
        except Exception as e:
            logger.debug("Aviso ao verificar schema de CPF/recuperação: %s", e)

    def _prepare_cpf_fields(
        self,
        cpf: Optional[str],
        require_cpf: bool,
        missing_msg: Optional[str] = None,
    ) -> Tuple[bool, Optional[str], Optional[str], str, str]:
        """
        Valida e prepara (ok, cpf_hash, cpf_lookup_digest, cpf_last2, error_msg).
        Se `cpf` estiver vazio/None e `require_cpf=False`, retorna campos vazios/NULL (sem gerar CPF automático).
        Quando informado (mesmo sendo opcional), valida estritamente formato e dígitos verificadores.
        """
        clean_cpf = (cpf or "").strip()
        if not clean_cpf:
            if not require_cpf:
                return True, None, None, "", ""
            if missing_msg:
                return False, None, None, "", missing_msg

        valid_c, digits, msg_c = validate_cpf(clean_cpf)
        if not valid_c:
            return False, None, None, "", msg_c

        return (
            True,
            hash_cpf(digits),
            compute_cpf_lookup_digest(digits),
            digits[-2:],
            "",
        )

    def count_users(self) -> int:
        """Retorna o número total de usuários cadastrados no sistema."""
        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute("SELECT COUNT(*) FROM users")
            row = cursor.fetchone()
            return row[0] if row else 0
        finally:
            conn.close()

    def get_user_by_id(self, user_id: int) -> Optional[User]:
        """Recupera um usuário atualizado pelo ID."""
        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)
            row = conn.execute("SELECT * FROM users WHERE id = ?", (user_id,)).fetchone()
            return User.from_row(row) if row else None
        finally:
            conn.close()

    def create_initial_admin(
        self,
        username: str,
        full_name: str,
        password: str,
        cpf: Optional[str] = None,
        require_cpf: bool = False,
    ) -> Tuple[Optional[User], str]:
        """
        Cria o primeiro usuário administrador do sistema durante o primeiro uso.
        Permitido somente quando não há usuários cadastrados.
        """
        if self.count_users() > 0:
            return None, "O administrador inicial já foi criado."

        valid_u, msg_u = validate_username(username)
        if not valid_u:
            return None, msg_u

        valid_p, msg_p = validate_password(password)
        if not valid_p:
            return None, msg_p

        if not full_name or not full_name.strip():
            return None, "O nome completo não pode estar em branco."

        ok_cpf, cpf_hash, cpf_digest, cpf_last2, msg_cpf = self._prepare_cpf_fields(
            cpf,
            require_cpf=require_cpf,
            missing_msg="O CPF é obrigatório para o usuário Administrador.",
        )
        if not ok_cpf:
            return None, msg_cpf

        now = get_current_timestamp()
        pwd_hash = hash_password(password)

        with get_db(self.db_path) as conn:
            self._ensure_cpf_and_recovery_schema(conn)
            cursor = conn.cursor()
            cursor.execute(
                """
                INSERT INTO users (
                    username, full_name, password_hash,
                    cpf_hash, cpf_lookup_digest, cpf_last2,
                    role, can_view_all_diaries, is_active, created_at, updated_at
                )
                VALUES (?, ?, ?, ?, ?, ?, 'admin', 1, 1, ?, ?)
                """,
                (
                    username.strip(),
                    full_name.strip(),
                    pwd_hash,
                    cpf_hash,
                    cpf_digest,
                    cpf_last2,
                    now,
                    now,
                ),
            )
            user_id = cursor.lastrowid
            cursor.execute("SELECT * FROM users WHERE id = ?", (user_id,))
            user_row = cursor.fetchone()
            return User.from_row(user_row), "Administrador inicial criado com sucesso!"

    def authenticate(self, username: str, password: str) -> Tuple[Optional[User], str]:
        """
        Autentica o usuário com base em seu login e senha.
        Retorna o objeto User autenticado ou mensagem de erro.
        """
        if not username or not password:
            return None, "Informe o usuário e a senha."

        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute("SELECT * FROM users WHERE username = ? COLLATE NOCASE", (username.strip(),))
            row = cursor.fetchone()

            if not row:
                return None, "Usuário ou senha incorretos."

            user = User.from_row(row)

            if not user.is_active:
                return None, "Esta conta de usuário foi desativada pelo administrador."

            if not verify_password(password, user.password_hash):
                return None, "Usuário ou senha incorretos."

            return user, "Autenticação realizada com sucesso."
        finally:
            conn.close()

    def create_user(
        self,
        creator: User,
        username: str,
        full_name: str,
        password: str,
        role: str = "user",
        can_view_all_diaries: bool = False,
        is_active: bool = True,
        cpf: Optional[str] = None,
        require_cpf: Optional[bool] = None,
    ) -> Tuple[Optional[User], str]:
        """
        Cria um novo usuário no sistema. Requer perfil de administrador.
        Por padrão, o CPF é obrigatório apenas para o perfil 'admin' e opcional para usuários comuns ('user').
        """
        if not creator.is_admin:
            return None, "Apenas administradores podem cadastrar novos usuários."

        valid_u, msg_u = validate_username(username)
        if not valid_u:
            return None, msg_u

        valid_p, msg_p = validate_password(password)
        if not valid_p:
            return None, msg_p

        if not full_name or not full_name.strip():
            return None, "O nome completo não pode estar em branco."

        role = "admin" if role == "admin" else "user"
        must_require_cpf = (role == "admin") if require_cpf is None else bool(require_cpf)

        ok_cpf, cpf_hash, cpf_digest, cpf_last2, msg_cpf = self._prepare_cpf_fields(
            cpf,
            require_cpf=must_require_cpf,
            missing_msg="O CPF é obrigatório para usuários com perfil de Administrador." if role == "admin" else None,
        )
        if not ok_cpf:
            return None, msg_cpf

        # Apenas admins podem ter permissão de ver outros diários
        can_view = 1 if (role == "admin" and can_view_all_diaries) else 0
        active_val = 1 if is_active else 0

        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)
            cursor = conn.cursor()
            cursor.execute("SELECT id FROM users WHERE username = ? COLLATE NOCASE", (username.strip(),))
            if cursor.fetchone():
                return None, f"O nome de usuário '{username.strip()}' já está em uso."

            if cpf_digest:
                cursor.execute(
                    "SELECT id FROM users WHERE cpf_lookup_digest = ?",
                    (cpf_digest,),
                )
                if cursor.fetchone():
                    return None, "Este CPF já está vinculado a outro usuário cadastrado."

            now = get_current_timestamp()
            pwd_hash = hash_password(password)

            cursor.execute(
                """
                INSERT INTO users (
                    username, full_name, password_hash,
                    cpf_hash, cpf_lookup_digest, cpf_last2,
                    role, can_view_all_diaries, is_active, created_at, updated_at
                )
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                """,
                (
                    username.strip(),
                    full_name.strip(),
                    pwd_hash,
                    cpf_hash,
                    cpf_digest,
                    cpf_last2,
                    role,
                    can_view,
                    active_val,
                    now,
                    now,
                ),
            )
            conn.commit()
            user_id = cursor.lastrowid
            cursor.execute("SELECT * FROM users WHERE id = ?", (user_id,))
            return User.from_row(cursor.fetchone()), "Usuário cadastrado com sucesso!"
        finally:
            conn.close()

    def register_user(
        self,
        username: str,
        full_name: str,
        password: str,
        cpf: Optional[str] = "",
    ) -> Tuple[Optional[User], str]:
        """
        Cadastra um novo usuário no sistema (auto-cadastro pelo botão da tela de Login).
        Cria o usuário com perfil padrão ('user') e ativo.
        Para usuários comuns, o CPF é opcional; quando informado, é validado e vinculado
        para habilitar a recuperação de senha por CPF.
        """
        valid_u, msg_u = validate_username(username)
        if not valid_u:
            return None, msg_u

        valid_p, msg_p = validate_password(password)
        if not valid_p:
            return None, msg_p

        if not full_name or not full_name.strip():
            return None, "O nome completo não pode estar em branco."

        ok_cpf, cpf_hash, cpf_digest, cpf_last2, msg_cpf = self._prepare_cpf_fields(
            cpf, require_cpf=False
        )
        if not ok_cpf:
            return None, msg_cpf

        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)
            cursor = conn.cursor()
            cursor.execute("SELECT id FROM users WHERE username = ? COLLATE NOCASE", (username.strip(),))
            if cursor.fetchone():
                return None, f"O nome de usuário '{username.strip()}' já está em uso."

            # Evita enumerar se determinado CPF já possui cadastro no sistema pelo formulário público
            if cpf_digest:
                cursor.execute(
                    "SELECT id FROM users WHERE cpf_lookup_digest = ?",
                    (cpf_digest,),
                )
                if cursor.fetchone():
                    return (
                        None,
                        "Não foi possível concluir o cadastro com os dados informados. "
                        "Verifique o CPF digitado ou entre em contato com o administrador.",
                    )

            now = get_current_timestamp()
            pwd_hash = hash_password(password)

            cursor.execute(
                """
                INSERT INTO users (
                    username, full_name, password_hash,
                    cpf_hash, cpf_lookup_digest, cpf_last2,
                    role, can_view_all_diaries, is_active, created_at, updated_at
                )
                VALUES (?, ?, ?, ?, ?, ?, 'user', 0, 1, ?, ?)
                """,
                (
                    username.strip(),
                    full_name.strip(),
                    pwd_hash,
                    cpf_hash,
                    cpf_digest,
                    cpf_last2,
                    now,
                    now,
                ),
            )
            conn.commit()
            user_id = cursor.lastrowid
            cursor.execute("SELECT * FROM users WHERE id = ?", (user_id,))
            return User.from_row(cursor.fetchone()), "Cadastro realizado com sucesso! Você já pode entrar."
        finally:
            conn.close()

    def set_user_cpf(
        self,
        user_id: int,
        cpf: str,
        requester: Optional[User] = None,
    ) -> Tuple[Optional[User], str]:
        """
        Vincula (ou atualiza) um CPF válido ao usuário especificado sem alterar outros dados.
        Usado para completar cadastros existentes no próximo acesso ou via gestão de usuários.
        """
        if requester is not None and requester.id != user_id and not requester.is_admin:
            return None, "Permissão negada para alterar o CPF de outro usuário."

        ok_cpf, cpf_hash, cpf_digest, cpf_last2, msg_cpf = self._prepare_cpf_fields(
            cpf, require_cpf=True
        )
        if not ok_cpf:
            return None, msg_cpf

        is_admin_editing_other = bool(requester is not None and requester.is_admin and requester.id != user_id)

        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)
            cursor = conn.cursor()
            target = cursor.execute("SELECT id FROM users WHERE id = ?", (user_id,)).fetchone()
            if not target:
                return None, "Usuário não encontrado."

            dup = cursor.execute(
                "SELECT id FROM users WHERE cpf_lookup_digest = ? AND id != ?",
                (cpf_digest, user_id),
            ).fetchone()
            if dup:
                if is_admin_editing_other:
                    return None, "Este CPF já está vinculado a outro usuário cadastrado."
                return (
                    None,
                    "Não foi possível vincular o CPF informado. "
                    "Verifique os números digitados ou contate o administrador.",
                )

            now = get_current_timestamp()
            cursor.execute(
                """
                UPDATE users
                SET cpf_hash = ?, cpf_lookup_digest = ?, cpf_last2 = ?, updated_at = ?
                WHERE id = ?
                """,
                (cpf_hash, cpf_digest, cpf_last2, now, user_id),
            )
            conn.commit()
            updated_row = cursor.execute("SELECT * FROM users WHERE id = ?", (user_id,)).fetchone()
            return (
                User.from_row(updated_row),
                "CPF cadastrado e validado com sucesso! A recuperação de senha já está habilitada para sua conta.",
            )
        finally:
            conn.close()

    # =========================================================================
    # Recuperação de Senha com CPF (Anti-Enumeração + Rate Limiting Persistente)
    # =========================================================================

    def _recovery_user_attempt_key(self, username: str) -> str:
        norm_u = (username or "").strip().lower()
        return "u:" + hashlib.sha256(norm_u.encode("utf-8")).hexdigest()

    def _cleanup_expired_recovery_tokens(self) -> None:
        now_mono = time.monotonic()
        expired = [tok for tok, meta in self._recovery_tokens.items() if float(meta["expires_at"]) <= now_mono]
        for tok in expired:
            self._recovery_tokens.pop(tok, None)

    def _check_recovery_lockout(self, conn, keys: List[str], now_epoch: float) -> Tuple[bool, int]:
        """Verifica se alguma chave de controle está temporariamente bloqueada."""
        max_remaining = 0
        for key in keys:
            row = conn.execute(
                "SELECT locked_until FROM password_recovery_attempts WHERE attempt_key = ?",
                (key,),
            ).fetchone()
            if row and row["locked_until"] and float(row["locked_until"]) > now_epoch:
                rem = int(float(row["locked_until"]) - now_epoch) + 1
                if rem > max_remaining:
                    max_remaining = rem
        return (max_remaining > 0, max_remaining)

    def _record_recovery_failure(
        self,
        conn,
        user_key: str,
        now_epoch: float,
        now_ts: str,
    ) -> int:
        """
        Registra tentativa falha persistente em `password_recovery_attempts` com bloqueio progressivo.
        Retorna os segundos de bloqueio caso o limite tenha sido atingido (0 caso contrário).
        """
        max_lock_secs = 0
        checks = [
            (user_key, self.RECOVERY_MAX_ATTEMPTS_PER_USER),
            ("__global__", self.RECOVERY_MAX_ATTEMPTS_GLOBAL),
        ]
        for key, threshold in checks:
            row = conn.execute(
                """
                SELECT failed_count, first_failed_at, locked_until
                FROM password_recovery_attempts
                WHERE attempt_key = ?
                """,
                (key,),
            ).fetchone()

            if row is None:
                failed_count = 1
                first_failed_at = now_epoch
                prev_locked = 0.0
            else:
                first_failed_at = float(row["first_failed_at"] or 0.0)
                prev_locked = float(row["locked_until"] or 0.0)
                if (now_epoch - first_failed_at) > self.RECOVERY_WINDOW_SECONDS and prev_locked <= now_epoch:
                    failed_count = 1
                    first_failed_at = now_epoch
                else:
                    failed_count = int(row["failed_count"] or 0) + 1

            locked_until = prev_locked
            if failed_count >= threshold:
                over = failed_count - threshold
                lock_secs = min(
                    self.RECOVERY_MAX_LOCKOUT_SECONDS,
                    self.RECOVERY_BASE_LOCKOUT_SECONDS * (2 ** min(over, 4)),
                )
                locked_until = max(locked_until, now_epoch + lock_secs)
                if lock_secs > max_lock_secs:
                    max_lock_secs = lock_secs

            conn.execute(
                """
                INSERT INTO password_recovery_attempts (
                    attempt_key, failed_count, first_failed_at, locked_until, updated_at
                )
                VALUES (?, ?, ?, ?, ?)
                ON CONFLICT(attempt_key) DO UPDATE SET
                    failed_count = excluded.failed_count,
                    first_failed_at = excluded.first_failed_at,
                    locked_until = excluded.locked_until,
                    updated_at = excluded.updated_at
                """,
                (key, failed_count, first_failed_at, locked_until, now_ts),
            )
        return max_lock_secs

    def _reset_recovery_attempts(self, conn, user_key: str) -> None:
        conn.execute("DELETE FROM password_recovery_attempts WHERE attempt_key = ?", (user_key,))
        conn.execute("DELETE FROM password_recovery_attempts WHERE attempt_key = '__global__'")

    def check_password_recovery_requirement(self, username: str) -> Tuple[str, str]:
        """
        Etapa 1 da recuperação de senha: determina se o fluxo deve solicitar o CPF
        para o usuário informado ou orientar a redefinição pelo Administrador.

        Retorna `(modo, mensagem)`:
        - `'invalid'`: nome de usuário não informado.
        - `'locked'`: conta ou recuperação global temporariamente bloqueada por rate limiting.
        - `'admin_reset_required'`: usuário comum ativo SEM CPF cadastrado — não solicita CPF
          e orienta que a redefinição de senha seja feita pelo Administrador no painel de Usuários.
        - `'require_cpf'`: usuário possui CPF cadastrado, é Administrador legado sem CPF, ou
          conta inexistente/inativa (mantendo proteção contra enumeração na validação do CPF).
        """
        clean_user = (username or "").strip()
        if not clean_user:
            return "invalid", "Informe o nome de usuário."

        user_key = self._recovery_user_attempt_key(clean_user)
        now_epoch = time.time()

        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)

            is_locked, wait_secs = self._check_recovery_lockout(conn, [user_key, "__global__"], now_epoch)
            if is_locked:
                return (
                    "locked",
                    f"Muitas tentativas de recuperação. Aguarde {_format_lockout_duration(wait_secs)} "
                    "antes de tentar novamente.",
                )

            row = conn.execute(
                "SELECT role, is_active, cpf_hash FROM users WHERE username = ? COLLATE NOCASE",
                (clean_user,),
            ).fetchone()

            if row and bool(row["is_active"]) and row["role"] != "admin" and not row["cpf_hash"]:
                return (
                    "admin_reset_required",
                    "Esta conta não possui CPF cadastrado para recuperação automática. "
                    "Solicite a um Administrador a redefinição de sua senha no painel de Usuários.",
                )

            return (
                "require_cpf",
                "Informe o CPF cadastrado na conta para validar sua identidade e cadastrar uma nova senha.",
            )
        finally:
            conn.close()

    def verify_password_recovery_identity(
        self,
        username: str,
        cpf: str,
    ) -> Tuple[Optional[str], str]:
        """
        Etapa de validação de identidade na recuperação de senha:
        - Aplica proteção persistente contra tentativas repetidas (rate limit + bloqueio progressivo).
        - Valida se o usuário ativo possui o CPF informado cadastrado (seja Administrador ou usuário comum com CPF).
        - Caso uma conta ativa de Administrador legado ainda NÃO possua CPF cadastrado e informe `111.111.111-11`,
          emite um token de recuperação marcado com `requires_cpf_registration=True`, exigindo
          obrigatoriamente o cadastro de um CPF verdadeiro antes de permitir a redefinição da senha.
        - Nunca revela se um CPF ou usuário específico existe no banco (mensagens idênticas + anti-timing).
        - Em caso de sucesso, retorna `(recovery_token, mensagem)` sem jamais exibir a senha antiga.
        """
        clean_user = (username or "").strip()
        if not clean_user:
            return None, "Informe o nome de usuário."

        raw_digits = normalize_cpf(cpf)
        is_legacy_bootstrap = (raw_digits == self.LEGACY_NO_CPF_RECOVERY_KEY)
        if not is_legacy_bootstrap:
            valid_cpf, cpf_digits, msg_cpf = validate_cpf(cpf)
            if not valid_cpf:
                return None, msg_cpf
        else:
            cpf_digits = raw_digits

        user_key = self._recovery_user_attempt_key(clean_user)
        now_epoch = time.time()
        now_ts = get_current_timestamp()

        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)

            # 1. Verifica bloqueio ativo antes de consultar a conta
            is_locked, wait_secs = self._check_recovery_lockout(conn, [user_key, "__global__"], now_epoch)
            if is_locked:
                return (
                    None,
                    f"Muitas tentativas de recuperação. Aguarde {_format_lockout_duration(wait_secs)} "
                    "antes de tentar novamente.",
                )

            # 2. Busca o usuário e executa verificação em tempo constante (anti-enumeração)
            row = conn.execute(
                "SELECT * FROM users WHERE username = ? COLLATE NOCASE",
                (clean_user,),
            ).fetchone()

            expected_digest = compute_cpf_lookup_digest(cpf_digits)
            matched = False
            requires_cpf_registration = False
            matched_user: Optional[User] = None

            if is_legacy_bootstrap:
                # Chave 111.111.111-11 só vale para conta ativa de Administrador legado que AINDA NÃO possui CPF cadastrado
                verify_cpf(cpf_digits, _get_dummy_cpf_hash())
                if row and bool(row["is_active"]) and row["role"] == "admin" and not row["cpf_hash"]:
                    matched = True
                    requires_cpf_registration = True
                    matched_user = User.from_row(row)
            elif row and bool(row["is_active"]) and row["cpf_hash"] and row["cpf_lookup_digest"]:
                hash_ok = verify_cpf(cpf_digits, row["cpf_hash"])
                digest_ok = hmac.compare_digest(expected_digest, str(row["cpf_lookup_digest"]))
                if hash_ok and digest_ok:
                    matched = True
                    matched_user = User.from_row(row)
            else:
                # Equaliza tempo de execução para não vazar existência de usuário ou CPF cadastrado
                verify_cpf(cpf_digits, _get_dummy_cpf_hash())

            if not matched or matched_user is None:
                lock_secs = self._record_recovery_failure(conn, user_key, now_epoch, now_ts)
                conn.commit()
                if lock_secs > 0:
                    return (
                        None,
                        "Os dados informados não foram validados. Limite de tentativas atingido: "
                        f"aguarde {_format_lockout_duration(lock_secs)} antes de tentar novamente.",
                    )
                return None, _GENERIC_RECOVERY_ERROR

            # 3. Validado com sucesso: limpa contador e emite token efêmero de uso único
            self._reset_recovery_attempts(conn, user_key)
            conn.commit()

            self._cleanup_expired_recovery_tokens()
            token = secrets.token_urlsafe(32)
            self._recovery_tokens[token] = {
                "user_id": matched_user.id,
                "username": matched_user.username,
                "expires_at": time.monotonic() + self.RECOVERY_TOKEN_TTL_SECONDS,
                "requires_cpf_registration": requires_cpf_registration,
                "pending_cpf_digits": None,
            }
            if requires_cpf_registration:
                return (
                    token,
                    "Esta conta ainda não possui CPF cadastrado. Informe seu CPF verdadeiro para continuar e redefinir a senha.",
                )
            return token, "Dados validados com sucesso! Cadastre sua nova senha abaixo."
        finally:
            conn.close()

    def recovery_token_requires_cpf(self, recovery_token: str) -> bool:
        """Indica se o token de recuperação exige cadastro prévio de um CPF verdadeiro."""
        self._cleanup_expired_recovery_tokens()
        token_data = self._recovery_tokens.get(recovery_token or "")
        if not token_data:
            return False
        return bool(token_data.get("requires_cpf_registration")) and not bool(
            token_data.get("pending_cpf_digits")
        )

    def bind_cpf_in_password_recovery(
        self,
        recovery_token: str,
        cpf: str,
    ) -> Tuple[bool, str]:
        """
        Etapa intermediária obrigatória para contas sem CPF que iniciaram a recuperação com
        `111.111.111-11`: valida o CPF verdadeiro (rejeitando `111.111.111-11`, CPFs inválidos
        e CPFs já vinculados a outra conta) e o vincula à sessão de recuperação para gravação
        atômica junto com a nova senha.
        """
        self._cleanup_expired_recovery_tokens()
        token_data = self._recovery_tokens.get(recovery_token or "")
        if not token_data:
            return (
                False,
                "A sessão de recuperação expirou ou é inválida. Reinicie a recuperação de senha.",
            )

        if not token_data.get("requires_cpf_registration"):
            return True, "CPF já vinculado à conta."

        valid_cpf, cpf_digits, msg_cpf = validate_cpf(cpf)
        if not valid_cpf:
            return False, msg_cpf

        user_id = int(token_data["user_id"])
        cpf_digest = compute_cpf_lookup_digest(cpf_digits)

        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)
            row = conn.execute(
                "SELECT id, is_active, cpf_hash FROM users WHERE id = ?",
                (user_id,),
            ).fetchone()
            if not row or not bool(row["is_active"]) or row["cpf_hash"]:
                self._recovery_tokens.pop(recovery_token, None)
                return False, "Não foi possível validar o cadastro de CPF para esta conta."

            dup = conn.execute(
                "SELECT id FROM users WHERE cpf_lookup_digest = ? AND id != ?",
                (cpf_digest, user_id),
            ).fetchone()
            if dup:
                return (
                    False,
                    "Não foi possível vincular o CPF informado. "
                    "Verifique os números digitados ou entre em contato com o administrador.",
                )

            # Armazena os dígitos validados no token efêmero e estende brevemente a validade para definir a senha
            token_data["pending_cpf_digits"] = cpf_digits
            token_data["expires_at"] = time.monotonic() + self.RECOVERY_TOKEN_TTL_SECONDS
            return True, "CPF validado com sucesso! Agora cadastre sua nova senha."
        finally:
            conn.close()

    def complete_password_recovery(
        self,
        recovery_token: str,
        new_password: str,
    ) -> Tuple[bool, str]:
        """
        Etapa final da recuperação de senha:
        - Valida token efêmero de uso único (expiração curta).
        - Caso a conta não possua CPF, exige que um CPF verdadeiro tenha sido validado
          em `bind_cpf_in_password_recovery` e grava o CPF + nova senha atomicamente.
        - Armazena a nova senha utilizando hash seguro (Argon2id/PBKDF2), nunca em texto puro.
        - Preserva integralmente todos os demais dados e configurações do usuário.
        """
        self._cleanup_expired_recovery_tokens()
        token_data = self._recovery_tokens.get(recovery_token or "")
        if not token_data:
            return (
                False,
                "A sessão de recuperação expirou ou é inválida. Reinicie a validação do CPF.",
            )

        requires_cpf = bool(token_data.get("requires_cpf_registration"))
        pending_cpf_digits = str(token_data.get("pending_cpf_digits") or "")
        if requires_cpf and not pending_cpf_digits:
            return (
                False,
                "É obrigatório informar e validar seu CPF verdadeiro antes de redefinir a senha.",
            )

        valid_p, msg_p = validate_password(new_password)
        if not valid_p:
            return False, msg_p

        # Consome o token (uso único)
        self._recovery_tokens.pop(recovery_token, None)
        user_id = int(token_data["user_id"])

        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)
            cursor = conn.cursor()
            row = cursor.execute(
                "SELECT id, username, is_active, cpf_hash FROM users WHERE id = ?",
                (user_id,),
            ).fetchone()
            if not row or not bool(row["is_active"]):
                return False, "Não foi possível concluir a redefinição de senha."

            now = get_current_timestamp()
            new_hash = hash_password(new_password)

            if requires_cpf:
                if row["cpf_hash"]:
                    return False, "Não foi possível concluir a redefinição de senha."
                ok_cpf, cpf_hash, cpf_digest, cpf_last2, msg_cpf = self._prepare_cpf_fields(
                    pending_cpf_digits, require_cpf=True
                )
                if not ok_cpf:
                    return False, msg_cpf
                dup = cursor.execute(
                    "SELECT id FROM users WHERE cpf_lookup_digest = ? AND id != ?",
                    (cpf_digest, user_id),
                ).fetchone()
                if dup:
                    return (
                        False,
                        "Não foi possível vincular o CPF informado. "
                        "Verifique os números digitados ou entre em contato com o administrador.",
                    )
                # Grava CPF validado + nova senha atomicamente, sem alterar outros dados/configurações
                cursor.execute(
                    """
                    UPDATE users
                    SET cpf_hash = ?, cpf_lookup_digest = ?, cpf_last2 = ?,
                        password_hash = ?, updated_at = ?
                    WHERE id = ?
                    """,
                    (cpf_hash, cpf_digest, cpf_last2, new_hash, now, user_id),
                )
            else:
                if not row["cpf_hash"]:
                    return False, "Não foi possível concluir a redefinição de senha."
                # Atualiza exclusivamente a senha e o carimbo de atualização
                cursor.execute(
                    "UPDATE users SET password_hash = ?, updated_at = ? WHERE id = ?",
                    (new_hash, now, user_id),
                )

            # Limpa credenciais salvas antigas caso pertencessem a este usuário
            self._clear_saved_credentials_if_matches(conn, row["username"], now)
            conn.commit()
            if requires_cpf:
                return (
                    True,
                    "CPF cadastrado e senha redefinida com sucesso! Utilize sua nova senha para entrar.",
                )
            return True, "Senha redefinida com sucesso! Utilize sua nova senha para entrar."
        finally:
            conn.close()

    def update_password(self, user_id: int, current_password: str, new_password: str) -> Tuple[bool, str]:
        """Permite que o usuário conectado altere a sua própria senha."""
        valid_p, msg_p = validate_password(new_password)
        if not valid_p:
            return False, msg_p

        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute("SELECT username, password_hash FROM users WHERE id = ?", (user_id,))
            row = cursor.fetchone()
            if not row:
                return False, "Usuário não encontrado."

            if not verify_password(current_password, row["password_hash"]):
                return False, "A senha atual informada está incorreta."

            now = get_current_timestamp()
            new_hash = hash_password(new_password)
            cursor.execute(
                "UPDATE users SET password_hash = ?, updated_at = ? WHERE id = ?",
                (new_hash, now, user_id),
            )
            # Se as credenciais salvas pertencerem a este usuário, atualiza a senha salva
            self._ensure_login_credentials_table(conn)
            cursor.execute(
                "SELECT remember_enabled, username FROM login_credentials WHERE id = 1"
            )
            saved_row = cursor.fetchone()
            if (
                saved_row
                and saved_row["remember_enabled"]
                and saved_row["username"].strip().lower() == row["username"].strip().lower()
            ):
                cursor.execute(
                    """
                    UPDATE login_credentials
                    SET password_protected = ?, updated_at = ?
                    WHERE id = 1
                    """,
                    (protect_saved_password(new_password), now),
                )
            conn.commit()
            return True, "Senha alterada com sucesso!"
        finally:
            conn.close()

    def admin_reset_password(self, admin_user: User, target_user_id: int, new_password: str) -> Tuple[bool, str]:
        """Permite que um administrador redefina a senha de outro usuário."""
        if not admin_user.is_admin:
            return False, "Permissão negada. Apenas administradores podem redefinir senhas."

        valid_p, msg_p = validate_password(new_password)
        if not valid_p:
            return False, msg_p

        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute("SELECT username FROM users WHERE id = ?", (target_user_id,))
            target_row = cursor.fetchone()
            now = get_current_timestamp()
            new_hash = hash_password(new_password)
            cursor.execute(
                "UPDATE users SET password_hash = ?, updated_at = ? WHERE id = ?",
                (new_hash, now, target_user_id),
            )
            if target_row:
                self._clear_saved_credentials_if_matches(conn, target_row["username"], now)
            conn.commit()
            return True, "Senha redefinida com sucesso pelo administrador."
        finally:
            conn.close()

    def list_users(self, requester: User) -> List[User]:
        """Lista todos os usuários cadastrados. Apenas administradores."""
        if not requester.is_admin:
            return [requester]

        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute("SELECT * FROM users ORDER BY full_name ASC")
            return [User.from_row(row) for row in cursor.fetchall()]
        finally:
            conn.close()

    def list_active_login_options(self) -> List[Tuple[str, str]]:
        """Retorna lista de (username, full_name) dos usuários ativos para troca rápida de conta."""
        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute(
                "SELECT username, full_name FROM users WHERE is_active = 1 ORDER BY full_name ASC"
            )
            return [(row["username"], row["full_name"]) for row in cursor.fetchall()]
        finally:
            conn.close()

    def update_user_permissions(
        self,
        requester: User,
        target_user_id: int,
        role: str,
        can_view_all_diaries: bool,
        is_active: bool,
        require_cpf_for_admin: bool = False,
    ) -> Tuple[bool, str]:
        """Atualiza permissões e status de ativação de um usuário."""
        if not requester.is_admin:
            return False, "Apenas administradores podem alterar permissões."

        role = "admin" if role == "admin" else "user"

        # Se for o próprio administrador, não permite desativar a si mesmo ou remover o perfil de admin
        if requester.id == target_user_id:
            if role != "admin" or not is_active:
                return False, "Você não pode remover seu próprio perfil de administrador nem desativar sua conta."

        conn = get_connection(self.db_path)
        try:
            self._ensure_cpf_and_recovery_schema(conn)
            cursor = conn.cursor()
            if require_cpf_for_admin and role == "admin":
                target_row = cursor.execute(
                    "SELECT cpf_hash FROM users WHERE id = ?",
                    (target_user_id,),
                ).fetchone()
                if not target_row:
                    return False, "Usuário não encontrado."
                if not target_row["cpf_hash"]:
                    return (
                        False,
                        "O CPF é obrigatório para usuários com perfil de Administrador. "
                        "Informe um CPF válido antes de atribuir o perfil de Administrador.",
                    )

            now = get_current_timestamp()
            can_view = 1 if (role == "admin" and can_view_all_diaries) else 0
            cursor.execute(
                """
                UPDATE users
                SET role = ?, can_view_all_diaries = ?, is_active = ?, updated_at = ?
                WHERE id = ?
                """,
                (role, can_view, 1 if is_active else 0, now, target_user_id),
            )
            conn.commit()
            return True, "Permissões atualizadas com sucesso!"
        finally:
            conn.close()

    def delete_user(self, requester: User, target_user_id: int) -> Tuple[bool, str]:
        """Exclui um usuário e suas anotações associadas."""
        if not requester.is_admin:
            return False, "Apenas administradores podem excluir usuários."

        if requester.id == target_user_id:
            return False, "Você não pode excluir sua própria conta enquanto conectado."

        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            # Verifica se é o último admin ativo
            cursor.execute("SELECT COUNT(*) FROM users WHERE role = 'admin' AND is_active = 1 AND id != ?", (target_user_id,))
            remaining_admins = cursor.fetchone()[0]

            cursor.execute("SELECT username, role FROM users WHERE id = ?", (target_user_id,))
            user_to_delete = cursor.fetchone()
            if not user_to_delete:
                return False, "Usuário não encontrado."

            if user_to_delete["role"] == "admin" and remaining_admins == 0:
                return False, "Não é possível excluir o único administrador ativo do sistema."

            self._clear_saved_credentials_if_matches(
                conn, user_to_delete["username"], get_current_timestamp()
            )
            cursor.execute("DELETE FROM users WHERE id = ?", (target_user_id,))
            conn.commit()
            return True, "Usuário excluído com sucesso."
        finally:
            conn.close()

    def _ensure_theme_column(self, conn) -> None:
        """Garante que a coluna theme_preference exista na tabela users."""
        try:
            cursor = conn.execute("PRAGMA table_info(users)")
            cols = {row["name"] for row in cursor.fetchall()}
            if "theme_preference" not in cols:
                conn.execute("ALTER TABLE users ADD COLUMN theme_preference TEXT NOT NULL DEFAULT 'dark'")
        except Exception as e:
            logger.debug("Aviso ao verificar coluna theme_preference: %s", e)

    def update_theme_preference(self, user_id: int, theme: str) -> bool:
        """
        Salva a preferência de tema ('dark' ou 'light') do usuário no banco de dados
        para que seja mantida ao logar novamente.
        """
        normalized_theme = "light" if str(theme).lower() == "light" else "dark"
        now = get_current_timestamp()
        try:
            with get_db(self.db_path) as conn:
                self._ensure_theme_column(conn)
                cursor = conn.cursor()
                cursor.execute(
                    "UPDATE users SET theme_preference = ?, updated_at = ? WHERE id = ?",
                    (normalized_theme, now, user_id),
                )
                return cursor.rowcount > 0
        except Exception as e:
            logger.warning("Erro ao salvar preferência de tema do usuário: %s", e)
            return False

    def get_last_theme_preference(self) -> str:
        """
        Retorna o último tema escolhido no sistema (para inicializar a tela de login),
        ou 'dark' como padrão.
        """
        conn = get_connection(self.db_path)
        try:
            self._ensure_theme_column(conn)
            cursor = conn.cursor()
            cursor.execute(
                "SELECT theme_preference FROM users ORDER BY updated_at DESC, id DESC LIMIT 1"
            )
            row = cursor.fetchone()
            if row and row["theme_preference"]:
                return "light" if str(row["theme_preference"]).lower() == "light" else "dark"
            return "dark"
        except Exception:
            return "dark"
        finally:
            conn.close()

    # =========================================================================
    # Credenciais Salvas na Tela de Login (Flag 'Salvar usuário e senha')
    # =========================================================================

    def _ensure_login_credentials_table(self, conn) -> None:
        """Garante que a tabela login_credentials exista mesmo em bancos legados."""
        try:
            conn.execute(CREATE_LOGIN_CREDENTIALS_TABLE)
        except Exception as e:
            logger.debug("Aviso ao verificar tabela login_credentials: %s", e)

    def _clear_saved_credentials_if_matches(self, conn, username: str, now: str) -> None:
        """Limpa as credenciais salvas se pertencerem ao usuário informado."""
        try:
            self._ensure_login_credentials_table(conn)
            cursor = conn.cursor()
            cursor.execute("SELECT username FROM login_credentials WHERE id = 1")
            row = cursor.fetchone()
            if row and row["username"].strip().lower() == (username or "").strip().lower():
                cursor.execute(
                    """
                    UPDATE login_credentials
                    SET remember_enabled = 0, username = '', password_protected = '', updated_at = ?
                    WHERE id = 1
                    """,
                    (now,),
                )
        except Exception as e:
            logger.debug("Aviso ao limpar credenciais salvas: %s", e)

    def save_login_credentials(self, username: str, password: str) -> bool:
        """
        Salva usuário e senha protegida localmente quando a flag 'Salvar usuário e senha'
        estiver marcada no login.
        """
        clean_user = (username or "").strip()
        if not clean_user or not password:
            return self.clear_saved_login_credentials()

        protected = protect_saved_password(password)
        now = get_current_timestamp()
        try:
            with get_db(self.db_path) as conn:
                self._ensure_login_credentials_table(conn)
                conn.execute(
                    """
                    INSERT INTO login_credentials (id, remember_enabled, username, password_protected, updated_at)
                    VALUES (1, 1, ?, ?, ?)
                    ON CONFLICT(id) DO UPDATE SET
                        remember_enabled = 1,
                        username = excluded.username,
                        password_protected = excluded.password_protected,
                        updated_at = excluded.updated_at
                    """,
                    (clean_user, protected, now),
                )
            return True
        except Exception as e:
            logger.warning("Erro ao salvar credenciais de login: %s", e)
            return False

    def clear_saved_login_credentials(self) -> bool:
        """Remove os dados de login salvos e desmarca a preferência."""
        now = get_current_timestamp()
        try:
            with get_db(self.db_path) as conn:
                self._ensure_login_credentials_table(conn)
                conn.execute(
                    """
                    INSERT INTO login_credentials (id, remember_enabled, username, password_protected, updated_at)
                    VALUES (1, 0, '', '', ?)
                    ON CONFLICT(id) DO UPDATE SET
                        remember_enabled = 0,
                        username = '',
                        password_protected = '',
                        updated_at = excluded.updated_at
                    """,
                    (now,),
                )
            return True
        except Exception as e:
            logger.warning("Erro ao limpar credenciais de login salvas: %s", e)
            return False

    def get_saved_login_credentials(self) -> Tuple[bool, str, str]:
        """
        Retorna (remember_enabled, username, password).
        Somente retorna dados preenchidos quando a flag estiver marcada, o usuário existir
        e estiver ativo, e a senha protegida puder ser recuperada com sucesso.
        """
        conn = get_connection(self.db_path)
        try:
            self._ensure_login_credentials_table(conn)
            cursor = conn.cursor()
            cursor.execute(
                """
                SELECT remember_enabled, username, password_protected
                FROM login_credentials
                WHERE id = 1
                """
            )
            row = cursor.fetchone()
            if not row or not row["remember_enabled"]:
                return False, "", ""

            username = (row["username"] or "").strip()
            protected = row["password_protected"] or ""
            if not username or not protected:
                return False, "", ""

            # Verifica se o usuário salvo ainda existe e está ativo
            cursor.execute(
                "SELECT is_active FROM users WHERE username = ? COLLATE NOCASE",
                (username,),
            )
            user_row = cursor.fetchone()
            if not user_row or not user_row["is_active"]:
                return False, "", ""

            password = unprotect_saved_password(protected)
            if not password:
                return False, "", ""

            return True, username, password
        except Exception as e:
            logger.debug("Erro ao recuperar credenciais salvas: %s", e)
            return False, "", ""
        finally:
            conn.close()
