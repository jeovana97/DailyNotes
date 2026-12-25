import sqlite3
import os
import threading
from contextlib import contextmanager
from typing import Any, Generator, Optional, Set, Tuple
import config
from utils.text_utils import remove_accents, normalize_text

# Cache em memória para evitar executar `os.makedirs` e `PRAGMA journal_mode = WAL`
# repetidamente a cada leitura simples no Windows (WAL persiste no arquivo .db).
_INITIALIZED_WAL_PATHS: Set[str] = set()
_WAL_LOCK = threading.Lock()


def reset_connection_cache(db_path: Optional[str] = None) -> None:
    """Limpa o cache de caminhos WAL (útil após restauração de backup que substitui o arquivo .db)."""
    with _WAL_LOCK:
        if db_path is None:
            _INITIALIZED_WAL_PATHS.clear()
        else:
            _INITIALIZED_WAL_PATHS.discard(os.path.abspath(db_path))


def get_connection(db_path: Optional[str] = None) -> sqlite3.Connection:
    """
    Cria e configura uma conexão com o banco de dados SQLite.
    - Habilita chaves estrangeiras (foreign keys)
    - Habilita modo WAL uma única vez por arquivo para evitar locks de escrita em leituras
    - Registra funções customizadas no SQLite para busca sem acentos
    """
    target_path = db_path or config.DB_PATH
    is_memory = (target_path == ":memory:")
    abs_path = "" if is_memory else os.path.abspath(target_path)

    needs_wal_init = False
    if not is_memory:
        if abs_path not in _INITIALIZED_WAL_PATHS:
            os.makedirs(os.path.dirname(abs_path), exist_ok=True)
            needs_wal_init = True

    conn = sqlite3.connect(target_path, timeout=20.0)
    conn.row_factory = sqlite3.Row

    # Configurações do SQLite voltadas para integridade e alta performance
    conn.execute("PRAGMA foreign_keys = ON;")
    conn.execute("PRAGMA temp_store = MEMORY;")
    conn.execute("PRAGMA cache_size = -16000;")
    if not is_memory:
        try:
            if needs_wal_init:
                conn.execute("PRAGMA journal_mode = WAL;")
                with _WAL_LOCK:
                    _INITIALIZED_WAL_PATHS.add(abs_path)
            conn.execute("PRAGMA synchronous = NORMAL;")
        except Exception:
            pass

    # Registra funções Python customizadas no SQLite para busca e normalização
    conn.create_function("remove_accents", 1, remove_accents)
    conn.create_function("lower_no_accents", 1, normalize_text)

    return conn


_FINGERPRINT_QUERIES = {
    "diaries": (
        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(updated_at), ''), "
        "COALESCE(SUM(LENGTH(COALESCE(content, '')) + LENGTH(COALESCE(formatting_json, ''))), 0) "
        "FROM diaries WHERE user_id = ?"
    ),
    "notes": (
        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(updated_at), ''), "
        "COALESCE(SUM(LENGTH(COALESCE(title, '')) + LENGTH(COALESCE(content, '')) + COALESCE(folder_id, 0) * 7), 0) "
        "FROM notes WHERE user_id = ?"
    ),
    "note_folders": (
        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(updated_at), ''), "
        "COALESCE(SUM(LENGTH(COALESCE(name, '')) + COALESCE(parent_id, 0) * 13 + COALESCE(ignore_in_search, 0) * 31), 0) "
        "FROM note_folders WHERE user_id = ?"
    ),
    "tarefas": (
        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(updated_at), ''), "
        "COALESCE(SUM(LENGTH(COALESCE(title, '')) + LENGTH(COALESCE(description, '')) + LENGTH(COALESCE(status, '')) + LENGTH(COALESCE(due_date, ''))), 0) "
        "FROM tarefas WHERE user_id = ?"
    ),
    "historico_tarefas": (
        "SELECT COUNT(*), COALESCE(MAX(h.id), 0), COALESCE(MAX(h.created_at), ''), "
        "COALESCE(SUM(LENGTH(COALESCE(h.note, ''))), 0) "
        "FROM historico_tarefas h JOIN tarefas t ON t.id = h.task_id WHERE t.user_id = ?"
    ),
    "lembretes_tarefas": (
        "SELECT COUNT(*), COALESCE(MAX(r.id), 0), COALESCE(MAX(r.updated_at), ''), "
        "COALESCE(SUM(COALESCE(r.is_active, 0) + COALESCE(r.is_sent, 0) * 2), 0) "
        "FROM lembretes_tarefas r JOIN tarefas t ON t.id = r.task_id WHERE t.user_id = ?"
    ),
    "schedules": (
        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(updated_at), ''), "
        "COALESCE(SUM(LENGTH(COALESCE(title, '')) + LENGTH(COALESCE(status, ''))), 0) "
        "FROM schedules WHERE user_id = ?"
    ),
    "import_history": (
        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(imported_at), ''), 0 "
        "FROM import_history WHERE user_id = ?"
    ),
    "users": (
        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(updated_at), ''), "
        "COALESCE(SUM(LENGTH(COALESCE(full_name, '')) + LENGTH(COALESCE(role, '')) + COALESCE(is_active, 0) * 17), 0) "
        "FROM users"
    ),
    "custom_dictionary": (
        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(created_at), ''), 0 "
        "FROM custom_dictionary"
    ),
}


def get_data_fingerprint(
    db_path: Optional[str],
    user_id: int,
    domains: Tuple[str, ...],
) -> Tuple[Any, ...]:
    """
    Calcula uma assinatura ultraleve (< 1 ms) dos dados do usuário nas tabelas informadas,
    permitindo que telas em cache detectem imediatamente se houve alguma alteração em outra tela
    (mesmo dentro do mesmo segundo) e evitem recarregar ou redesenhar widgets quando nada mudou.
    """
    conn = get_connection(db_path)
    parts = []
    try:
        cur = conn.cursor()
        for dom in domains:
            sql = _FINGERPRINT_QUERIES.get(dom)
            if not sql:
                continue
            try:
                if "?" in sql:
                    row = cur.execute(sql, (user_id,)).fetchone()
                else:
                    row = cur.execute(sql).fetchone()
                if row:
                    parts.append(
                        (
                            dom,
                            int(row[0] or 0),
                            int(row[1] or 0),
                            str(row[2] or ""),
                            int(row[3] or 0),
                        )
                    )
                else:
                    parts.append((dom, 0, 0, "", 0))
            except Exception:
                parts.append((dom, -1, -1, "", -1))
    finally:
        conn.close()
    return tuple(parts)


@contextmanager
def get_db(db_path: Optional[str] = None) -> Generator[sqlite3.Connection, None, None]:
    """
    Context manager para transações seguras no banco de dados.
    Faz commit se tudo ocorrer bem, ou rollback em caso de exceção.
    """
    conn = get_connection(db_path)
    try:
        yield conn
        conn.commit()
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()
