"""
Serviço centralizado de gerenciamento de imagens embutidas nas notas (Diário e Notas & Pastas).

Responsabilidades:
- Armazenar arquivos de imagem na pasta dedicada `images/` na raiz do aplicativo, separada do SQLite
- Salvar no SQLite apenas caminhos relativos POSIX (`images/YYYY/MM/<hash>.<ext>`) e metadados leves
- Deduplicação automática por conteúdo (SHA-256) evitando arquivos duplicados em disco e no backup
- Controle de vínculos (reference counting) por nota/diário em `note_images` e `note_image_links`
- Proteção contra perda de imagens durante edições não salvas, Undo/Redo, movimentações ou exclusões
- Limpeza segura de imagens e arquivos órfãos sem vínculo com nenhuma nota.
"""

import datetime
import hashlib
import io
import json
import logging
import os
import posixpath
import threading
from typing import Any, Dict, List, Optional, Set, Tuple

from PIL import Image

import config
from database.connection import get_connection, get_db
from database.schema import (
    CREATE_NOTE_IMAGES_INDEXES,
    CREATE_NOTE_IMAGES_TABLE,
    CREATE_NOTE_IMAGES_TRIGGERS,
    CREATE_NOTE_IMAGE_LINKS_TABLE,
)
from utils.date_utils import get_current_timestamp

logger = logging.getLogger(__name__)

SUPPORTED_IMAGE_EXTENSIONS: Dict[str, Tuple[str, str]] = {
    ".png": (".png", "image/png"),
    ".jpg": (".jpg", "image/jpeg"),
    ".jpeg": (".jpg", "image/jpeg"),
    ".gif": (".gif", "image/gif"),
    ".bmp": (".bmp", "image/bmp"),
    ".webp": (".webp", "image/webp"),
}

PIL_FORMAT_TO_EXT: Dict[str, Tuple[str, str]] = {
    "PNG": (".png", "image/png"),
    "JPEG": (".jpg", "image/jpeg"),
    "GIF": (".gif", "image/gif"),
    "BMP": (".bmp", "image/bmp"),
    "WEBP": (".webp", "image/webp"),
}

IMAGE_FILE_DIALOG_TYPES = [
    ("Imagens", "*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp"),
    ("PNG", "*.png"),
    ("JPEG", "*.jpg;*.jpeg"),
    ("GIF", "*.gif"),
    ("BMP", "*.bmp"),
    ("WebP", "*.webp"),
    ("Todos os Arquivos", "*.*"),
]


def resolve_images_dir(
    db_path: Optional[str] = None,
    images_dir: Optional[str] = None,
) -> str:
    """
    Resolve o diretório raiz onde os arquivos físicos de imagem são armazenados.
    - Quando usa o banco padrão do aplicativo (`config.DB_PATH`), retorna `config.IMAGES_DIR`
      (`<raiz_do_app>/images`, ou fallback gravável em `%LOCALAPPDATA%/DiarioAnotacoes/images`).
    - Quando usa um `db_path` customizado (ex.: testes ou instalação alternativa):
      se o banco estiver dentro de uma pasta `data/`, usa `<pai_de_data>/images`;
      caso contrário, usa `<pasta_do_db>/images`.
    """
    if images_dir:
        return os.path.abspath(images_dir)

    if not db_path:
        return os.path.abspath(config.IMAGES_DIR)

    norm_db = os.path.normcase(os.path.abspath(db_path))
    norm_default = os.path.normcase(os.path.abspath(config.DB_PATH))
    if norm_db == norm_default:
        return os.path.abspath(config.IMAGES_DIR)

    db_dir = os.path.dirname(os.path.abspath(db_path))
    if os.path.basename(db_dir).lower() == "data":
        return os.path.join(os.path.dirname(db_dir), config.IMAGES_DIR_NAME)
    return os.path.join(db_dir, config.IMAGES_DIR_NAME)


def normalize_relative_image_path(rel_path: Optional[str]) -> str:
    """
    Normaliza um caminho relativo de imagem para o formato POSIX seguro
    `images/YYYY/MM/arquivo.ext`, rejeitando caminhos absolutos e path traversal (`..`).
    Retorna '' se o caminho for inválido.
    """
    if not rel_path or not isinstance(rel_path, str):
        return ""
    raw = rel_path.strip().replace("\\", "/")
    if not raw or raw.startswith("/") or ":" in raw:
        return ""

    norm = posixpath.normpath(raw)
    if norm in (".", "..") or norm.startswith("../") or "/../" in norm:
        return ""

    prefix = f"{config.IMAGES_DIR_NAME}/"
    if not norm.startswith(prefix):
        norm = f"{prefix}{norm}"

    sub = norm[len(prefix):]
    if not sub or sub.startswith("/") or ".." in sub.split("/"):
        return ""
    return norm


def relative_path_to_subpath(rel_path: str) -> str:
    """Converte 'images/2026/12/abc.png' para o subcaminho interno '2026/12/abc.png'."""
    norm = normalize_relative_image_path(rel_path)
    if not norm:
        return ""
    prefix = f"{config.IMAGES_DIR_NAME}/"
    return norm[len(prefix):]


def extract_image_specs_from_formatting(formatting_json: Optional[str]) -> List[Dict[str, str]]:
    """Extrai a lista normalizada de especificações de imagens de `formatting_json`."""
    if not formatting_json or not isinstance(formatting_json, str):
        return []
    raw = formatting_json.strip()
    if not raw or '"images"' not in raw:
        return []
    try:
        data = json.loads(raw)
    except Exception:
        return []
    if not isinstance(data, dict):
        return []
    imgs = data.get("images")
    if not isinstance(imgs, list):
        return []

    specs: List[Dict[str, str]] = []
    for item in imgs:
        if not isinstance(item, dict):
            continue
        rel = normalize_relative_image_path(item.get("path"))
        if not rel:
            continue
        idx = str(item.get("index") or "1.0").strip() or "1.0"
        name = str(item.get("name") or os.path.basename(rel)).strip()
        specs.append({"path": rel, "index": idx, "name": name})
    return specs


def extract_image_paths_from_formatting(formatting_json: Optional[str]) -> List[str]:
    """Extrai os caminhos relativos únicos de imagens referenciadas em `formatting_json`."""
    seen: Set[str] = set()
    ordered: List[str] = []
    for spec in extract_image_specs_from_formatting(formatting_json):
        rel = spec["path"]
        if rel not in seen:
            seen.add(rel)
            ordered.append(rel)
    return ordered


def compute_sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def compute_sha256_file(file_path: str) -> str:
    h = hashlib.sha256()
    with open(file_path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


class ImageService:
    """
    Gerencia importação, deduplicação, resolução de caminhos relativos, vínculos
    relacionais e limpeza segura de imagens das notas.
    """

    # Protege caminhos recém-inseridos em editores abertos antes do primeiro salvamento
    _pending_lock = threading.Lock()
    _pending_paths_by_db: Dict[str, Set[str]] = {}

    def __init__(
        self,
        db_path: Optional[str] = None,
        images_dir: Optional[str] = None,
    ):
        self.db_path = db_path or config.DB_PATH
        self.images_dir = resolve_images_dir(self.db_path, images_dir=images_dir)
        self._db_key = os.path.normcase(os.path.abspath(self.db_path))
        self._ensure_tables()

    def _ensure_tables(self) -> None:
        try:
            conn = get_connection(self.db_path)
            try:
                with conn:
                    conn.execute(CREATE_NOTE_IMAGES_TABLE)
                    conn.execute(CREATE_NOTE_IMAGE_LINKS_TABLE)
                    for stmt in CREATE_NOTE_IMAGES_INDEXES.strip().split(";"):
                        s = stmt.strip()
                        if s:
                            conn.execute(s)
                    conn.executescript(CREATE_NOTE_IMAGES_TRIGGERS)
            finally:
                conn.close()
        except Exception as e:
            logger.warning("Aviso ao verificar tabelas de imagens: %s", e)

    # ==========================================================================
    # Proteção de sessão (imagens em edição ainda não salva / Undo ativo)
    # ==========================================================================

    def register_pending_path(self, rel_path: str) -> None:
        norm = normalize_relative_image_path(rel_path)
        if not norm:
            return
        with self._pending_lock:
            self._pending_paths_by_db.setdefault(self._db_key, set()).add(norm)

    def unregister_pending_paths(self, rel_paths: Set[str]) -> None:
        if not rel_paths:
            return
        with self._pending_lock:
            bucket = self._pending_paths_by_db.get(self._db_key)
            if bucket:
                for p in rel_paths:
                    norm = normalize_relative_image_path(p)
                    bucket.discard(norm)

    def get_pending_paths(self) -> Set[str]:
        with self._pending_lock:
            return set(self._pending_paths_by_db.get(self._db_key, set()))

    # ==========================================================================
    # Resolução de caminhos relativos <-> absolutos
    # ==========================================================================

    def resolve_absolute_path(self, relative_path: Optional[str]) -> Optional[str]:
        """Resolve um caminho relativo salvo no SQLite para o arquivo físico em `self.images_dir`."""
        sub = relative_path_to_subpath(relative_path or "")
        if not sub:
            return None
        base_abs = os.path.abspath(self.images_dir)
        candidate = os.path.abspath(os.path.join(base_abs, *sub.split("/")))
        try:
            if os.path.commonpath([base_abs, candidate]) != base_abs:
                return None
        except ValueError:
            return None
        return candidate

    # ==========================================================================
    # Importação com validação Pillow, gravação atômica e deduplicação SHA-256
    # ==========================================================================

    def _inspect_image_bytes(self, raw_bytes: bytes, fallback_ext: str = ".png") -> Tuple[str, str, int, int]:
        """Valida se os bytes formam uma imagem real e retorna (ext, mime, width, height)."""
        if not raw_bytes:
            raise ValueError("O arquivo de imagem está vazio.")

        try:
            with Image.open(io.BytesIO(raw_bytes)) as img:
                fmt = (img.format or "").upper()
                width, height = img.size
                img.verify()
        except Exception as e:
            raise ValueError(f"Arquivo de imagem inválido ou corrompido: {e}") from e

        if fmt in PIL_FORMAT_TO_EXT:
            ext, mime = PIL_FORMAT_TO_EXT[fmt]
        elif fallback_ext.lower() in SUPPORTED_IMAGE_EXTENSIONS:
            ext, mime = SUPPORTED_IMAGE_EXTENSIONS[fallback_ext.lower()]
        else:
            ext, mime = (".png", "image/png")

        return ext, mime, int(width), int(height)

    def _write_atomic(self, abs_path: str, raw_bytes: bytes) -> None:
        os.makedirs(os.path.dirname(abs_path), exist_ok=True)
        tmp_path = f"{abs_path}.tmp.{os.getpid()}.{threading.get_ident()}"
        try:
            with open(tmp_path, "wb") as f:
                f.write(raw_bytes)
                f.flush()
                os.fsync(f.fileno())
            os.replace(tmp_path, abs_path)
        finally:
            if os.path.exists(tmp_path):
                try:
                    os.remove(tmp_path)
                except Exception:
                    pass

    def _store_image_bytes(
        self,
        raw_bytes: bytes,
        original_name: str,
        fallback_ext: str = ".png",
    ) -> Dict[str, Any]:
        ext, mime, width, height = self._inspect_image_bytes(raw_bytes, fallback_ext=fallback_ext)
        file_hash = compute_sha256_bytes(raw_bytes)
        file_size = len(raw_bytes)
        clean_orig = os.path.basename((original_name or "").strip()) or f"imagem{ext}"
        now_ts = get_current_timestamp()

        os.makedirs(self.images_dir, exist_ok=True)

        with get_db(self.db_path) as conn:
            cursor = conn.cursor()
            existing = cursor.execute(
                "SELECT * FROM note_images WHERE file_hash = ? ORDER BY id ASC LIMIT 1",
                (file_hash,),
            ).fetchone()

            if existing:
                rel_path = normalize_relative_image_path(existing["relative_path"])
                abs_path = self.resolve_absolute_path(rel_path)
                if abs_path:
                    # Se o arquivo físico sumiu ou divergiu, restaura no mesmo caminho relativo
                    needs_rewrite = not os.path.isfile(abs_path)
                    if not needs_rewrite:
                        try:
                            if os.path.getsize(abs_path) != file_size:
                                needs_rewrite = True
                        except Exception:
                            needs_rewrite = True
                    if needs_rewrite:
                        self._write_atomic(abs_path, raw_bytes)

                    self.register_pending_path(rel_path)
                    return {
                        "id": existing["id"],
                        "relative_path": rel_path,
                        "abs_path": abs_path,
                        "original_name": existing["original_name"] or clean_orig,
                        "file_hash": file_hash,
                        "mime_type": existing["mime_type"] or mime,
                        "file_size": file_size,
                        "width": existing["width"] or width,
                        "height": existing["height"] or height,
                        "deduplicated": True,
                    }

            # Imagem nova: gera caminho relativo determinístico por ano/mês + hash
            now_dt = datetime.datetime.now()
            rel_path = f"{config.IMAGES_DIR_NAME}/{now_dt.year:04d}/{now_dt.month:02d}/{file_hash[:24]}{ext}"
            rel_path = normalize_relative_image_path(rel_path)
            abs_path = self.resolve_absolute_path(rel_path)
            if not abs_path:
                raise RuntimeError("Não foi possível resolver o caminho de destino da imagem.")

            # Se por extrema raridade já existir colisão de prefixo com hash diferente, usa hash completo
            if os.path.isfile(abs_path):
                try:
                    if compute_sha256_file(abs_path) != file_hash:
                        rel_path = f"{config.IMAGES_DIR_NAME}/{now_dt.year:04d}/{now_dt.month:02d}/{file_hash}{ext}"
                        abs_path = self.resolve_absolute_path(rel_path)
                except Exception:
                    pass

            self._write_atomic(abs_path, raw_bytes)

            cursor.execute(
                """
                INSERT INTO note_images (
                    relative_path, original_name, file_hash, mime_type,
                    file_size, width, height, created_at
                )
                VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(relative_path) DO UPDATE SET
                    file_hash = excluded.file_hash,
                    file_size = excluded.file_size,
                    width = excluded.width,
                    height = excluded.height
                """,
                (rel_path, clean_orig, file_hash, mime, file_size, width, height, now_ts),
            )
            row = cursor.execute(
                "SELECT * FROM note_images WHERE relative_path = ?",
                (rel_path,),
            ).fetchone()

        self.register_pending_path(rel_path)
        return {
            "id": row["id"],
            "relative_path": rel_path,
            "abs_path": abs_path,
            "original_name": clean_orig,
            "file_hash": file_hash,
            "mime_type": mime,
            "file_size": file_size,
            "width": width,
            "height": height,
            "deduplicated": False,
        }

    def import_image_bytes(
        self,
        raw_bytes: bytes,
        original_name: str = "",
        fallback_ext: str = ".png",
    ) -> Dict[str, Any]:
        """Importa uma imagem a partir de bytes em memória (ex.: clipboard interno) com deduplicação SHA-256."""
        return self._store_image_bytes(
            raw_bytes,
            original_name=original_name or f"imagem{fallback_ext}",
            fallback_ext=fallback_ext or ".png",
        )

    def import_image_file(self, source_file_path: str) -> Dict[str, Any]:
        """Importa uma imagem selecionada do computador para `images/` e registra sua referência."""
        if not source_file_path or not os.path.isfile(source_file_path):
            raise FileNotFoundError("Arquivo de imagem não encontrado.")

        orig_name = os.path.basename(source_file_path)
        _, raw_ext = os.path.splitext(orig_name)
        with open(source_file_path, "rb") as f:
            raw_bytes = f.read()

        return self._store_image_bytes(
            raw_bytes=raw_bytes,
            original_name=orig_name,
            fallback_ext=raw_ext or ".png",
        )

    def import_pil_image(self, pil_image: Image.Image, original_name: str = "") -> Dict[str, Any]:
        """Importa uma imagem Pillow (ex.: print colado da área de transferência) como PNG."""
        if pil_image is None:
            raise ValueError("Nenhuma imagem válida foi fornecida.")

        buf = io.BytesIO()
        img_to_save = pil_image
        if img_to_save.mode not in ("RGB", "RGBA", "L", "LA"):
            img_to_save = img_to_save.convert("RGBA")
        img_to_save.save(buf, format="PNG", optimize=True)
        raw_bytes = buf.getvalue()

        if not original_name:
            ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
            original_name = f"print_{ts}.png"

        return self._store_image_bytes(
            raw_bytes=raw_bytes,
            original_name=original_name,
            fallback_ext=".png",
        )

    def get_image_by_path(self, relative_path: str) -> Optional[Dict[str, Any]]:
        norm = normalize_relative_image_path(relative_path)
        if not norm:
            return None
        conn = get_connection(self.db_path)
        try:
            row = conn.execute(
                "SELECT * FROM note_images WHERE relative_path = ?",
                (norm,),
            ).fetchone()
            if not row:
                return None
            return dict(row)
        finally:
            conn.close()

    # ==========================================================================
    # Sincronização de vínculos e limpeza segura de órfãs
    # ==========================================================================

    def _ensure_image_record_in_conn(self, conn, rel_path: str) -> Optional[int]:
        """Garante que um `relative_path` referenciado possua registro em `note_images`."""
        norm = normalize_relative_image_path(rel_path)
        if not norm:
            return None
        row = conn.execute(
            "SELECT id FROM note_images WHERE relative_path = ?",
            (norm,),
        ).fetchone()
        if row:
            return int(row["id"])

        abs_path = self.resolve_absolute_path(norm)
        if not abs_path or not os.path.isfile(abs_path):
            return None

        try:
            with open(abs_path, "rb") as f:
                raw_bytes = f.read()
            _, mime, width, height = self._inspect_image_bytes(
                raw_bytes, fallback_ext=os.path.splitext(norm)[1] or ".png"
            )
            file_hash = compute_sha256_bytes(raw_bytes)
            file_size = len(raw_bytes)
        except Exception:
            file_hash = compute_sha256_file(abs_path)
            file_size = os.path.getsize(abs_path)
            mime = "image/png"
            width, height = 0, 0

        now_ts = get_current_timestamp()
        cur = conn.execute(
            """
            INSERT INTO note_images (
                relative_path, original_name, file_hash, mime_type,
                file_size, width, height, created_at
            )
            VALUES (?, ?, ?, ?, ?, ?, ?, ?)
            """,
            (norm, os.path.basename(norm), file_hash, mime, file_size, width, height, now_ts),
        )
        return int(cur.lastrowid)

    def _collect_all_referenced_paths_in_conn(self, conn) -> Set[str]:
        """
        Defesa em profundidade: coleta todos os `relative_path` referenciados tanto em
        `note_image_links` quanto em `diaries.formatting_json` e `notes.formatting_json`.
        """
        refs: Set[str] = set()

        for row in conn.execute(
            """
            SELECT DISTINCT ni.relative_path
            FROM note_images ni
            JOIN note_image_links l ON l.image_id = ni.id
            """
        ).fetchall():
            norm = normalize_relative_image_path(row["relative_path"])
            if norm:
                refs.add(norm)

        for tbl in ("diaries", "notes"):
            try:
                rows = conn.execute(
                    f"SELECT formatting_json FROM {tbl} WHERE formatting_json LIKE '%\"images\"%'"
                ).fetchall()
                for row in rows:
                    for rel in extract_image_paths_from_formatting(row["formatting_json"]):
                        refs.add(rel)
            except Exception:
                pass

        return refs

    def sync_owner_images(
        self,
        owner_type: str,
        owner_id: int,
        image_specs_or_paths: List[Any],
        protected_paths: Optional[Set[str]] = None,
        cleanup_orphans: bool = True,
    ) -> Dict[str, Any]:
        """
        Sincroniza os vínculos de imagens de uma nota ('note') ou diário ('diary')
        no SQLite e, opcionalmente, remove imagens que ficaram sem vínculo em TODO o sistema.
        """
        if owner_type not in ("diary", "note"):
            raise ValueError(f"owner_type inválido: {owner_type}")

        # Normaliza entrada (aceita List[str] ou List[Dict{'path','index'}])
        desired_map: Dict[str, str] = {}
        for item in image_specs_or_paths or []:
            if isinstance(item, dict):
                rel = normalize_relative_image_path(item.get("path"))
                pos = str(item.get("index") or "")
            else:
                rel = normalize_relative_image_path(str(item))
                pos = ""
            if rel and rel not in desired_map:
                desired_map[rel] = pos

        now_ts = get_current_timestamp()
        linked_ids: Set[int] = set()

        with get_db(self.db_path) as conn:
            for rel, pos in desired_map.items():
                img_id = self._ensure_image_record_in_conn(conn, rel)
                if img_id is None:
                    continue
                linked_ids.add(img_id)
                conn.execute(
                    """
                    INSERT INTO note_image_links (image_id, owner_type, owner_id, position_index, created_at)
                    VALUES (?, ?, ?, ?, ?)
                    ON CONFLICT(image_id, owner_type, owner_id) DO UPDATE SET
                        position_index = excluded.position_index
                    """,
                    (img_id, owner_type, owner_id, pos, now_ts),
                )

            if linked_ids:
                placeholders = ",".join("?" for _ in linked_ids)
                conn.execute(
                    f"""
                    DELETE FROM note_image_links
                    WHERE owner_type = ? AND owner_id = ?
                      AND image_id NOT IN ({placeholders})
                    """,
                    (owner_type, owner_id, *linked_ids),
                )
            else:
                conn.execute(
                    "DELETE FROM note_image_links WHERE owner_type = ? AND owner_id = ?",
                    (owner_type, owner_id),
                )

        # Libera do conjunto de pendentes os caminhos que agora estão salvos no banco
        if desired_map:
            self.unregister_pending_paths(set(desired_map.keys()))

        cleanup_res = {"removed_db": 0, "removed_files": 0}
        if cleanup_orphans:
            cleanup_res = self.cleanup_unlinked_images(
                protected_paths=protected_paths,
                clean_orphan_files=True,
            )

        return {
            "linked_count": len(linked_ids),
            **cleanup_res,
        }

    def rebuild_all_links_from_notes(self) -> int:
        """
        Reconstrói os vínculos em `note_image_links` a partir de todas as notas e diários
        existentes no banco (útil após restauração de backup ou migração).
        """
        total_links = 0
        now_ts = get_current_timestamp()
        with get_db(self.db_path) as conn:
            # Remove vínculos cujos donos não existem mais
            conn.execute(
                """
                DELETE FROM note_image_links
                WHERE (owner_type = 'diary' AND owner_id NOT IN (SELECT id FROM diaries))
                   OR (owner_type = 'note' AND owner_id NOT IN (SELECT id FROM notes))
                """
            )
            for owner_type, table in (("diary", "diaries"), ("note", "notes")):
                rows = conn.execute(
                    f"SELECT id, formatting_json FROM {table} WHERE formatting_json LIKE '%\"images\"%'"
                ).fetchall()
                for row in rows:
                    owner_id = int(row["id"])
                    specs = extract_image_specs_from_formatting(row["formatting_json"])
                    seen_ids: Set[int] = set()
                    for spec in specs:
                        img_id = self._ensure_image_record_in_conn(conn, spec["path"])
                        if img_id is None or img_id in seen_ids:
                            continue
                        seen_ids.add(img_id)
                        conn.execute(
                            """
                            INSERT INTO note_image_links (image_id, owner_type, owner_id, position_index, created_at)
                            VALUES (?, ?, ?, ?, ?)
                            ON CONFLICT(image_id, owner_type, owner_id) DO UPDATE SET
                                position_index = excluded.position_index
                            """,
                            (img_id, owner_type, owner_id, spec["index"], now_ts),
                        )
                        total_links += 1
        return total_links

    def cleanup_unlinked_images(
        self,
        protected_paths: Optional[Set[str]] = None,
        clean_orphan_files: bool = True,
    ) -> Dict[str, int]:
        """
        Remove com segurança:
        1. Registros em `note_images` sem vínculo em `note_image_links` nem em `formatting_json`
           e seus respectivos arquivos físicos;
        2. (Se `clean_orphan_files=True`) Arquivos físicos soltos em `images/` sem vínculo algum.
        Nunca remove arquivos presentes em `protected_paths` ou no conjunto de sessão ativa.
        """
        protected: Set[str] = set()
        for p in (protected_paths or set()) | self.get_pending_paths():
            norm = normalize_relative_image_path(p)
            if norm:
                protected.add(norm)

        removed_db = 0
        removed_files = 0
        files_to_remove: List[str] = []

        with get_db(self.db_path) as conn:
            # Limpa vínculos pendentes caso algum dono tenha sido apagado fora do trigger
            conn.execute(
                """
                DELETE FROM note_image_links
                WHERE (owner_type = 'diary' AND owner_id NOT IN (SELECT id FROM diaries))
                   OR (owner_type = 'note' AND owner_id NOT IN (SELECT id FROM notes))
                """
            )
            referenced = self._collect_all_referenced_paths_in_conn(conn)
            keep_set = referenced | protected

            all_rows = conn.execute("SELECT id, relative_path FROM note_images").fetchall()
            orphan_ids: List[int] = []
            for row in all_rows:
                rel = normalize_relative_image_path(row["relative_path"])
                if not rel or rel not in keep_set:
                    orphan_ids.append(int(row["id"]))
                    if rel:
                        abs_p = self.resolve_absolute_path(rel)
                        if abs_p:
                            files_to_remove.append(abs_p)

            if orphan_ids:
                placeholders = ",".join("?" for _ in orphan_ids)
                conn.execute(f"DELETE FROM note_images WHERE id IN ({placeholders})", tuple(orphan_ids))
                removed_db = len(orphan_ids)

        for abs_p in files_to_remove:
            if os.path.isfile(abs_p):
                try:
                    os.remove(abs_p)
                    removed_files += 1
                except Exception as e:
                    logger.warning("Não foi possível remover imagem órfã %s: %s", abs_p, e)

        if clean_orphan_files and os.path.isdir(self.images_dir):
            removed_files += self._cleanup_unreferenced_disk_files(keep_set)

        self._remove_empty_subdirs(self.images_dir)
        return {"removed_db": removed_db, "removed_files": removed_files}

    def _cleanup_unreferenced_disk_files(self, keep_relative_paths: Set[str]) -> int:
        removed = 0
        base_abs = os.path.abspath(self.images_dir)
        for root, _dirs, files in os.walk(base_abs):
            for fname in files:
                # Nunca remove arquivos de controle/temporários em uso
                if fname.startswith(".") or ".tmp." in fname:
                    continue
                full_path = os.path.join(root, fname)
                rel_sub = os.path.relpath(full_path, base_abs).replace("\\", "/")
                rel_posix = normalize_relative_image_path(f"{config.IMAGES_DIR_NAME}/{rel_sub}")
                if not rel_posix or rel_posix not in keep_relative_paths:
                    try:
                        os.remove(full_path)
                        removed += 1
                    except Exception as e:
                        logger.warning("Não foi possível remover arquivo órfão %s: %s", full_path, e)
        return removed

    @staticmethod
    def _remove_empty_subdirs(root_dir: str) -> None:
        if not root_dir or not os.path.isdir(root_dir):
            return
        root_abs = os.path.abspath(root_dir)
        for current, dirs, files in os.walk(root_abs, topdown=False):
            if os.path.abspath(current) == root_abs:
                continue
            if not dirs and not files:
                try:
                    os.rmdir(current)
                except Exception:
                    pass

    # ==========================================================================
    # Consultas de integridade (usadas em Backup, Restauração e Testes)
    # ==========================================================================

    def list_linked_images(self) -> List[Dict[str, Any]]:
        """Retorna todas as imagens ativamente vinculadas a pelo menos uma nota ou diário."""
        conn = get_connection(self.db_path)
        try:
            rows = conn.execute(
                """
                SELECT ni.*, COUNT(l.id) AS ref_count
                FROM note_images ni
                JOIN note_image_links l ON l.image_id = ni.id
                GROUP BY ni.id
                ORDER BY ni.id ASC
                """
            ).fetchall()
            return [dict(r) for r in rows]
        finally:
            conn.close()

    def get_owner_image_paths(self, owner_type: str, owner_id: int) -> List[str]:
        conn = get_connection(self.db_path)
        try:
            rows = conn.execute(
                """
                SELECT ni.relative_path
                FROM note_image_links l
                JOIN note_images ni ON ni.id = l.image_id
                WHERE l.owner_type = ? AND l.owner_id = ?
                ORDER BY l.id ASC
                """,
                (owner_type, owner_id),
            ).fetchall()
            return [r["relative_path"] for r in rows]
        finally:
            conn.close()

    def verify_all_linked_images_present(self) -> Tuple[bool, List[str]]:
        """Verifica se 100% das imagens vinculadas no banco existem fisicamente no disco."""
        conn = get_connection(self.db_path)
        try:
            refs = self._collect_all_referenced_paths_in_conn(conn)
        finally:
            conn.close()

        missing: List[str] = []
        for rel in sorted(refs):
            abs_p = self.resolve_absolute_path(rel)
            if not abs_p or not os.path.isfile(abs_p):
                missing.append(rel)
        return (len(missing) == 0), missing
