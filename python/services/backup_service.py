import os
import re
import csv
import json
import shutil
import sqlite3
import logging
import datetime
import threading
from typing import List, Dict, Any, Tuple, Optional, Set
import config
from database.connection import get_connection
from database.schema import CREATE_BACKUP_SETTINGS_TABLE
from models.diary import DiaryEntry
from services.image_service import (
    ImageService,
    compute_sha256_file,
    extract_image_paths_from_formatting,
    normalize_relative_image_path,
    relative_path_to_subpath,
    resolve_images_dir,
)
from utils.date_utils import format_date_br, get_current_timestamp, get_today_iso

logger = logging.getLogger(__name__)

WEEKDAY_NAMES_PT = [
    "Segunda-feira",
    "Terça-feira",
    "Quarta-feira",
    "Quinta-feira",
    "Sexta-feira",
    "Sábado",
    "Domingo",
]


class BackupService:
    DEFAULT_RETENTION_DAYS = 7
    MANIFEST_FILENAME = ".backup_manifest.json"

    def __init__(self, db_path: Optional[str] = None, images_dir: Optional[str] = None):
        self.db_path = db_path or config.DB_PATH
        self.images_dir = resolve_images_dir(self.db_path, images_dir=images_dir)
        self.last_backup_stats: Dict[str, Any] = {}
        self.last_restore_stats: Dict[str, Any] = {}
        self._ensure_settings_table()

    def _ensure_settings_table(self) -> None:
        """Garante que a tabela de configuração de backup automático exista no banco."""
        try:
            conn = get_connection(self.db_path)
            try:
                with conn:
                    conn.execute(CREATE_BACKUP_SETTINGS_TABLE)
                    cursor = conn.execute("PRAGMA table_info(backup_settings)")
                    cols = {row["name"] for row in cursor.fetchall()}
                    if "retention_days" not in cols:
                        conn.execute(
                            f"ALTER TABLE backup_settings ADD COLUMN retention_days INTEGER NOT NULL DEFAULT {self.DEFAULT_RETENTION_DAYS}"
                        )
            finally:
                conn.close()
        except Exception as e:
            logger.warning("Aviso ao verificar tabela backup_settings: %s", e)

    def get_auto_backup_settings(self) -> Dict[str, Any]:
        """Retorna as configurações atuais de backup automático."""
        default_dir = os.path.join(config.DATA_DIR, "backups")
        defaults = {
            "enabled": False,
            "target_dir": default_dir,
            "schedule_date": get_today_iso(),
            "schedule_time": "18:00",
            "repeat_daily": True,
            "retention_days": self.DEFAULT_RETENTION_DAYS,
            "last_run_at": "",
            "last_backup_file": "",
            "updated_at": "",
        }
        try:
            conn = get_connection(self.db_path)
            try:
                row = conn.execute("SELECT * FROM backup_settings WHERE id = 1").fetchone()
                if not row:
                    return defaults
                row_keys = row.keys()
                retention_val = (
                    int(row["retention_days"])
                    if "retention_days" in row_keys and row["retention_days"]
                    else self.DEFAULT_RETENTION_DAYS
                )
                return {
                    "enabled": bool(row["enabled"]),
                    "target_dir": row["target_dir"] or default_dir,
                    "schedule_date": row["schedule_date"] or get_today_iso(),
                    "schedule_time": row["schedule_time"] or "18:00",
                    "repeat_daily": bool(row["repeat_daily"]),
                    "retention_days": max(1, retention_val),
                    "last_run_at": row["last_run_at"] or "",
                    "last_backup_file": row["last_backup_file"] or "",
                    "updated_at": row["updated_at"] or "",
                }
            finally:
                conn.close()
        except Exception as e:
            logger.warning("Erro ao ler configurações de backup automático: %s", e)
            return defaults

    def save_auto_backup_settings(
        self,
        enabled: bool,
        target_dir: str,
        schedule_date_iso: str,
        schedule_time: str,
        repeat_daily: bool = True,
        retention_days: int = DEFAULT_RETENTION_DAYS,
    ) -> Tuple[bool, str]:
        """Valida e salva as configurações de backup automático no banco de dados."""
        target_dir = (target_dir or "").strip()
        if not target_dir:
            return False, "Informe o local (pasta) onde o arquivo de backup será salvo."

        try:
            os.makedirs(target_dir, exist_ok=True)
        except Exception as e:
            return False, f"Não foi possível acessar ou criar a pasta de destino:\n{e}"

        # Valida horário (HH:MM)
        raw_time = (schedule_time or "").strip()
        parts = raw_time.split(":")
        if len(parts) != 2 or not parts[0].isdigit() or not parts[1].isdigit():
            return False, "Horário inválido. Informe no formato HH:MM (ex: 18:00 ou 08:30)."

        hour = int(parts[0])
        minute = int(parts[1])
        if not (0 <= hour <= 23 and 0 <= minute <= 59):
            return False, "Horário inválido. A hora deve estar entre 00 e 23 e os minutos entre 00 e 59."

        normalized_time = f"{hour:02d}:{minute:02d}"

        if not schedule_date_iso:
            schedule_date_iso = get_today_iso()

        retention_days = max(1, int(retention_days or self.DEFAULT_RETENTION_DAYS))
        now_ts = get_current_timestamp()
        try:
            conn = get_connection(self.db_path)
            try:
                with conn:
                    existing = conn.execute("SELECT id FROM backup_settings WHERE id = 1").fetchone()
                    if existing:
                        conn.execute(
                            """
                            UPDATE backup_settings
                            SET enabled = ?,
                                target_dir = ?,
                                schedule_date = ?,
                                schedule_time = ?,
                                repeat_daily = ?,
                                retention_days = ?,
                                updated_at = ?
                            WHERE id = 1
                            """,
                            (
                                1 if enabled else 0,
                                target_dir,
                                schedule_date_iso,
                                normalized_time,
                                1 if repeat_daily else 0,
                                retention_days,
                                now_ts,
                            ),
                        )
                    else:
                        conn.execute(
                            """
                            INSERT INTO backup_settings (
                                id, enabled, target_dir, schedule_date, schedule_time,
                                repeat_daily, retention_days, last_run_at, last_backup_file, updated_at
                            )
                            VALUES (1, ?, ?, ?, ?, ?, ?, '', '', ?)
                            """,
                            (
                                1 if enabled else 0,
                                target_dir,
                                schedule_date_iso,
                                normalized_time,
                                1 if repeat_daily else 0,
                                retention_days,
                                now_ts,
                            ),
                        )
            finally:
                conn.close()

            # Aplica imediatamente a política de retenção de 7 dias na pasta configurada
            self.cleanup_old_backups(target_dir=target_dir, retention_days=retention_days)

            status_txt = "ATIVADO" if enabled else "DESATIVADO"
            return (
                True,
                f"Configuração de Backup Automático ({status_txt}) salva com sucesso! "
                f"(Retenção semanal ativa: mantém apenas os últimos {retention_days} dias).",
            )
        except Exception as e:
            logger.error("Erro ao salvar configurações de backup automático: %s", e)
            return False, f"Erro ao salvar configuração: {e}"

    @staticmethod
    def _extract_backup_datetime(file_path: str) -> datetime.datetime:
        """
        Extrai a data/hora de geração de um arquivo de backup pelo padrão no nome
        (ex: backup_diario_auto_20261106_180000.db) ou pela data de modificação do arquivo.
        """
        fname = os.path.basename(file_path)
        match = re.search(r"(\d{8})(?:_(\d{6}))?", fname)
        if match:
            date_part = match.group(1)
            time_part = match.group(2) or "000000"
            try:
                return datetime.datetime.strptime(f"{date_part}_{time_part}", "%Y%m%d_%H%M%S")
            except ValueError:
                pass
        try:
            mtime = os.path.getmtime(file_path)
            return datetime.datetime.fromtimestamp(mtime)
        except Exception:
            return datetime.datetime.now()

    @staticmethod
    def _is_managed_backup_file(filename: str) -> bool:
        """Verifica se o arquivo na pasta é um backup gerenciado do sistema (.db)."""
        lower = filename.lower()
        return lower.startswith("backup_diario") and lower.endswith(".db")

    def list_managed_backups(self, target_dir: Optional[str] = None) -> List[Dict[str, Any]]:
        """
        Lista os arquivos de backup gerenciados na pasta informada (ou na pasta do backup automático),
        ordenados do mais recente para o mais antigo.
        """
        if not target_dir:
            settings = self.get_auto_backup_settings()
            target_dir = settings.get("target_dir") or ""

        if not target_dir or not os.path.isdir(target_dir):
            return []

        items: List[Dict[str, Any]] = []
        try:
            for entry in os.scandir(target_dir):
                if not entry.is_file() or not self._is_managed_backup_file(entry.name):
                    continue
                dt = self._extract_backup_datetime(entry.path)
                try:
                    size_bytes = entry.stat().st_size
                except Exception:
                    size_bytes = 0
                items.append(
                    {
                        "filename": entry.name,
                        "path": entry.path,
                        "datetime": dt,
                        "date_iso": dt.strftime("%Y-%m-%d"),
                        "weekday": WEEKDAY_NAMES_PT[dt.weekday()],
                        "size_bytes": size_bytes,
                    }
                )
        except Exception as e:
            logger.warning("Erro ao listar backups na pasta %s: %s", target_dir, e)

        items.sort(key=lambda x: (x["datetime"], x["filename"]), reverse=True)
        return items

    def cleanup_old_backups(
        self,
        target_dir: str,
        retention_days: int = DEFAULT_RETENTION_DAYS,
        now: Optional[datetime.datetime] = None,
        keep_file: Optional[str] = None,
    ) -> List[str]:
        """
        Aplica a rotação semanal / retenção de `retention_days` (padrão: 7 dias):
        1. Mantém apenas os arquivos dos últimos `retention_days` dias (ex: 7 dias).
        2. Quando um novo backup é gerado na semana seguinte (ex: 7 dias depois, no mesmo dia da semana)
           ou no mesmo dia, o arquivo antigo correspondente é removido/substituído pelo novo.
        3. Garante que no máximo `retention_days` arquivos diários permaneçam na pasta.
        Retorna a lista de caminhos dos arquivos removidos.
        """
        if not target_dir or not os.path.isdir(target_dir):
            return []

        retention_days = max(1, int(retention_days or self.DEFAULT_RETENTION_DAYS))
        ref_dt = now or datetime.datetime.now()
        ref_date = ref_dt.date()
        # Janela de 7 dias: hoje (dia 0) até 6 dias atrás = 7 dias no total.
        # Qualquer arquivo com idade >= 7 dias (ex: mesmo dia da semana passada) é substituído/removido.
        oldest_allowed_date = ref_date - datetime.timedelta(days=retention_days - 1)

        keep_norm = os.path.normcase(os.path.abspath(keep_file)) if keep_file else None
        backups = self.list_managed_backups(target_dir)

        # Garante que keep_file, se existir, seja tratado como prioridade máxima no seu dia
        if keep_norm:
            backups.sort(
                key=lambda x: (
                    1 if os.path.normcase(os.path.abspath(x["path"])) == keep_norm else 0,
                    x["datetime"],
                    x["filename"],
                ),
                reverse=True,
            )

        removed_files: List[str] = []
        seen_dates = set()
        kept_count = 0

        for item in backups:
            fpath = item["path"]
            fpath_norm = os.path.normcase(os.path.abspath(fpath))
            file_date = item["datetime"].date()

            is_explicit_keep = keep_norm is not None and fpath_norm == keep_norm

            should_delete = False
            if not is_explicit_keep:
                # 1. Expirado pela janela de 7 dias (idade >= retention_days, ou seja, da semana passada ou anterior)
                if file_date < oldest_allowed_date:
                    should_delete = True
                # 2. Já existe um backup mais recente para esta mesma data (substitui backup anterior do mesmo dia)
                elif file_date in seen_dates:
                    should_delete = True
                # 3. Já atingiu o limite máximo de 7 arquivos diários mantidos
                elif kept_count >= retention_days:
                    should_delete = True

            if should_delete:
                try:
                    os.remove(fpath)
                    removed_files.append(fpath)
                    logger.info("Backup antigo removido pela rotação de %d dias: %s", retention_days, fpath)
                except Exception as e:
                    logger.warning("Não foi possível remover backup antigo %s: %s", fpath, e)
            else:
                seen_dates.add(file_date)
                kept_count += 1

        return removed_files

    def check_and_run_due_auto_backup(
        self, now: Optional[datetime.datetime] = None
    ) -> Tuple[bool, Optional[str]]:
        """
        Verifica se há um backup automático agendado pendente para execução no momento atual.
        Se estiver no horário/data programados e ainda não tiver sido executado para o ciclo,
        gera o arquivo .db automaticamente na pasta configurada e aplica a retenção de 7 dias,
        substituindo os arquivos da semana anterior.
        Retorna (executou_backup, caminho_do_arquivo).
        """
        settings = self.get_auto_backup_settings()
        if not settings.get("enabled"):
            return False, None

        target_dir = (settings.get("target_dir") or "").strip()
        if not target_dir:
            return False, None

        now_dt = now or datetime.datetime.now()
        retention_days = int(settings.get("retention_days") or self.DEFAULT_RETENTION_DAYS)

        # Mesmo antes do horário, garante limpeza de arquivos vencidos (> 7 dias) se a pasta existir
        if os.path.isdir(target_dir):
            self.cleanup_old_backups(
                target_dir=target_dir,
                retention_days=retention_days,
                now=now_dt,
            )

        today_iso = now_dt.strftime("%Y-%m-%d")
        now_ts = now_dt.strftime("%Y-%m-%d %H:%M:%S")

        sched_date = settings.get("schedule_date") or today_iso
        sched_time = settings.get("schedule_time") or "18:00"
        repeat_daily = bool(settings.get("repeat_daily"))
        last_run_at = settings.get("last_run_at") or ""

        if repeat_daily:
            # Se a data inicial agendada for no futuro, aguarda chegar na data
            if today_iso < sched_date:
                return False, None
            due_timestamp = f"{today_iso} {sched_time}:00"
        else:
            # Executa na data e horário específicos configurados
            due_timestamp = f"{sched_date} {sched_time}:00"

        if now_ts < due_timestamp:
            return False, None

        if last_run_at and last_run_at >= due_timestamp:
            return False, None

        filename = f"backup_diario_auto_{now_dt.strftime('%Y%m%d_%H%M%S')}.db"
        dest_file_path = os.path.join(target_dir, filename)

        ok, _ = self.create_database_backup(dest_file_path)
        if not ok:
            return False, None

        # Aplica rotação semanal (mantém apenas 7 dias e substitui o da semana anterior)
        self.cleanup_old_backups(
            target_dir=target_dir,
            retention_days=retention_days,
            now=now_dt,
            keep_file=dest_file_path,
        )

        try:
            conn = get_connection(self.db_path)
            try:
                with conn:
                    conn.execute(
                        """
                        UPDATE backup_settings
                        SET last_run_at = ?, last_backup_file = ?
                        WHERE id = 1
                        """,
                        (now_ts, dest_file_path),
                    )
            finally:
                conn.close()
        except Exception as e:
            logger.warning("Erro ao registrar execução do backup automático: %s", e)

        logger.info("Backup automático gerado com sucesso em: %s", dest_file_path)
        return True, dest_file_path

    # ==========================================================================
    # Auxiliares de Backup Incremental e Restauração Segura de Imagens
    # ==========================================================================

    @staticmethod
    def _collect_snapshot_image_paths(sqlite_file_path: str) -> Set[str]:
        """
        Extrai diretamente de um arquivo SQLite (snapshot ou backup) todos os caminhos
        relativos de imagens vinculadas às notas/diários, garantindo consistência exata
        entre o estado do banco e o conjunto de arquivos de imagem.
        """
        refs: Set[str] = set()
        conn = sqlite3.connect(sqlite_file_path)
        conn.row_factory = sqlite3.Row
        try:
            tables = {
                r["name"]
                for r in conn.execute("SELECT name FROM sqlite_master WHERE type='table'").fetchall()
            }
            if "note_images" in tables and "note_image_links" in tables:
                rows = conn.execute(
                    """
                    SELECT DISTINCT ni.relative_path
                    FROM note_images ni
                    JOIN note_image_links l ON l.image_id = ni.id
                    """
                ).fetchall()
                for row in rows:
                    norm = normalize_relative_image_path(row["relative_path"])
                    if norm:
                        refs.add(norm)

            for tbl in ("diaries", "notes"):
                if tbl not in tables:
                    continue
                cols = {r["name"] for r in conn.execute(f"PRAGMA table_info({tbl})").fetchall()}
                if "formatting_json" not in cols:
                    continue
                rows = conn.execute(
                    f"SELECT formatting_json FROM {tbl} WHERE formatting_json LIKE '%\"images\"%'"
                ).fetchall()
                for row in rows:
                    for rel in extract_image_paths_from_formatting(row["formatting_json"]):
                        refs.add(rel)
        finally:
            conn.close()
        return refs

    @staticmethod
    def _resolve_under_dir(base_dir: str, rel_posix_path: str) -> Optional[str]:
        sub = relative_path_to_subpath(rel_posix_path)
        if not sub:
            return None
        base_abs = os.path.abspath(base_dir)
        target = os.path.abspath(os.path.join(base_abs, *sub.split("/")))
        try:
            if os.path.commonpath([base_abs, target]) != base_abs:
                return None
        except ValueError:
            return None
        return target

    @staticmethod
    def _copy_file_atomic(src_abs: str, dest_abs: str) -> None:
        """Copia um arquivo preservando metadados (mtime) via gravação atômica (.tmp -> replace)."""
        os.makedirs(os.path.dirname(dest_abs), exist_ok=True)
        tmp_path = f"{dest_abs}.tmp.{os.getpid()}.{threading.get_ident()}"
        try:
            shutil.copy2(src_abs, tmp_path)
            os.replace(tmp_path, dest_abs)
        finally:
            if os.path.exists(tmp_path):
                try:
                    os.remove(tmp_path)
                except Exception:
                    pass

    def _load_backup_manifest(self, backup_images_dir: str) -> Dict[str, Dict[str, Any]]:
        manifest_path = os.path.join(backup_images_dir, self.MANIFEST_FILENAME)
        if not os.path.isfile(manifest_path):
            return {}
        try:
            with open(manifest_path, "r", encoding="utf-8") as f:
                data = json.load(f)
            files = data.get("files") if isinstance(data, dict) else None
            return files if isinstance(files, dict) else {}
        except Exception:
            return {}

    def _write_backup_manifest(
        self,
        backup_images_dir: str,
        backup_db_filename: str,
        files_meta: Dict[str, Dict[str, Any]],
    ) -> None:
        os.makedirs(backup_images_dir, exist_ok=True)
        manifest_path = os.path.join(backup_images_dir, self.MANIFEST_FILENAME)
        tmp_path = f"{manifest_path}.tmp.{os.getpid()}.{threading.get_ident()}"
        payload = {
            "version": 1,
            "completed": True,
            "backup_file": backup_db_filename,
            "updated_at": get_current_timestamp(),
            "files": files_meta,
        }
        try:
            with open(tmp_path, "w", encoding="utf-8") as f:
                json.dump(payload, f, ensure_ascii=False, indent=2)
                f.flush()
                os.fsync(f.fileno())
            os.replace(tmp_path, manifest_path)
        finally:
            if os.path.exists(tmp_path):
                try:
                    os.remove(tmp_path)
                except Exception:
                    pass

    def _stage_incremental_images(
        self,
        snapshot_refs: Set[str],
        backup_images_dir: str,
    ) -> Tuple[Dict[str, Dict[str, Any]], Dict[str, int]]:
        """
        FASE 2 (somente aditiva/atualização): copia para `backup_images_dir` apenas as imagens
        novas ou modificadas presentes no snapshot, sem apagar nenhum arquivo antigo no destino.
        Preserva integralmente a estrutura relativa de pastas (YYYY/MM/<arquivo>).
        """
        prev_manifest = self._load_backup_manifest(backup_images_dir)
        new_manifest_files: Dict[str, Dict[str, Any]] = {}
        stats = {
            "copied_new": 0,
            "copied_modified": 0,
            "skipped_unchanged": 0,
            "removed_deleted": 0,
            "total_images": 0,
        }

        if snapshot_refs:
            os.makedirs(backup_images_dir, exist_ok=True)

        for rel_path in sorted(snapshot_refs):
            src_abs = self._resolve_under_dir(self.images_dir, rel_path)
            dest_abs = self._resolve_under_dir(backup_images_dir, rel_path)
            if not src_abs or not dest_abs or not os.path.isfile(src_abs):
                logger.warning("Imagem referenciada no banco não encontrada na origem: %s", rel_path)
                continue

            src_stat = os.stat(src_abs)
            src_size = int(src_stat.st_size)
            src_mtime_ns = int(src_stat.st_mtime_ns)
            subpath = relative_path_to_subpath(rel_path)

            if not os.path.isfile(dest_abs):
                # Nova imagem -> copia atomicamente
                self._copy_file_atomic(src_abs, dest_abs)
                sha256 = compute_sha256_file(dest_abs)
                stats["copied_new"] += 1
            else:
                dest_stat = os.stat(dest_abs)
                dest_size = int(dest_stat.st_size)
                dest_mtime_ns = int(dest_stat.st_mtime_ns)
                prev_entry = prev_manifest.get(subpath) if isinstance(prev_manifest, dict) else None

                unchanged = False
                sha256 = ""
                if src_size == dest_size:
                    if (
                        isinstance(prev_entry, dict)
                        and prev_entry.get("size") == src_size
                        and prev_entry.get("mtime_ns") == src_mtime_ns
                        and dest_mtime_ns == src_mtime_ns
                        and prev_entry.get("sha256")
                    ):
                        # Caminho rápido O(1): tamanho e mtime batem exatamente com o manifesto anterior
                        unchanged = True
                        sha256 = str(prev_entry["sha256"])
                    else:
                        # Verifica conteúdo real via SHA-256 para evitar cópia desnecessária
                        src_hash = compute_sha256_file(src_abs)
                        dest_hash = compute_sha256_file(dest_abs)
                        if src_hash == dest_hash:
                            unchanged = True
                            sha256 = src_hash
                        else:
                            sha256 = src_hash

                if unchanged:
                    stats["skipped_unchanged"] += 1
                else:
                    self._copy_file_atomic(src_abs, dest_abs)
                    sha256 = compute_sha256_file(dest_abs)
                    stats["copied_modified"] += 1

            # Atualiza stat final do destino para consistência no manifesto
            final_dest_stat = os.stat(dest_abs)
            new_manifest_files[subpath] = {
                "relative_path": rel_path,
                "size": int(final_dest_stat.st_size),
                "mtime_ns": int(final_dest_stat.st_mtime_ns),
                "sha256": sha256,
            }
            stats["total_images"] += 1

        return new_manifest_files, stats

    def _verify_staged_backup_images(
        self,
        expected_manifest_files: Dict[str, Dict[str, Any]],
        backup_images_dir: str,
    ) -> None:
        """Verifica que todas as imagens esperadas estão presentes e íntegras antes de podar obsoletas."""
        for subpath, meta in expected_manifest_files.items():
            rel_path = meta.get("relative_path") or f"{config.IMAGES_DIR_NAME}/{subpath}"
            dest_abs = self._resolve_under_dir(backup_images_dir, rel_path)
            if not dest_abs or not os.path.isfile(dest_abs):
                raise IOError(f"Verificação do backup falhou: imagem ausente no destino ({rel_path}).")
            if os.path.getsize(dest_abs) != int(meta.get("size", -1)):
                raise IOError(f"Verificação do backup falhou: tamanho divergente no destino ({rel_path}).")

    def _prune_deleted_backup_images(
        self,
        expected_subpaths: Set[str],
        backup_images_dir: str,
    ) -> int:
        """
        FASE 4 (executada SOMENTE após o backup do SQLite e das novas imagens estar 100% concluído
        e validado): remove da pasta de backup as imagens excluídas do aplicativo e pastas vazias.
        """
        if not os.path.isdir(backup_images_dir):
            return 0

        removed = 0
        base_abs = os.path.abspath(backup_images_dir)
        for root, _dirs, files in os.walk(base_abs):
            for fname in files:
                if fname == self.MANIFEST_FILENAME or ".tmp." in fname:
                    continue
                full_path = os.path.join(root, fname)
                sub = os.path.relpath(full_path, base_abs).replace("\\", "/")
                if sub not in expected_subpaths:
                    try:
                        os.remove(full_path)
                        removed += 1
                    except Exception as e:
                        logger.warning("Não foi possível remover imagem excluída do backup %s: %s", full_path, e)

        ImageService._remove_empty_subdirs(base_abs)
        return removed

    def create_database_backup(self, destination_file_path: str) -> Tuple[bool, str]:
        """
        Gera uma cópia de segurança (backup) consistente do banco de dados SQLite
        e executa o backup incremental sincronizado da pasta `images/` em duas fases:
        1. Snapshot consistente do SQLite em arquivo temporário (.tmp);
        2. Cópia incremental (somente imagens novas ou modificadas, preservando estrutura de pastas);
        3. Verificação de integridade + promoção atômica do .db e gravação do manifesto;
        4. Remoção segura de imagens excluídas do backup SOMENTE após conclusão bem-sucedida.
        """
        if not destination_file_path:
            return False, "Caminho de destino do backup não informado."

        dest_abs = os.path.abspath(destination_file_path)
        dest_dir = os.path.dirname(dest_abs)
        backup_images_dir = os.path.join(dest_dir, config.IMAGES_DIR_NAME)
        tmp_db_path = f"{dest_abs}.tmp.{os.getpid()}.{threading.get_ident()}"

        try:
            os.makedirs(dest_dir, exist_ok=True)

            # FASE 1: Snapshot consistente do SQLite em arquivo temporário
            source_conn = get_connection(self.db_path)
            dest_conn = sqlite3.connect(tmp_db_path)
            try:
                source_conn.backup(dest_conn)
            finally:
                dest_conn.close()
                source_conn.close()

            # Coleta as referências de imagens diretamente do snapshot do banco (consistência exata)
            snapshot_refs = self._collect_snapshot_image_paths(tmp_db_path)

            # FASE 2: Cópia incremental das imagens (apenas novas ou modificadas; nada é apagado ainda)
            new_manifest_files, img_stats = self._stage_incremental_images(
                snapshot_refs=snapshot_refs,
                backup_images_dir=backup_images_dir,
            )

            # FASE 3: Verificação das imagens copiadas + commit atômico do .db e manifesto
            self._verify_staged_backup_images(new_manifest_files, backup_images_dir)
            os.replace(tmp_db_path, dest_abs)

            if new_manifest_files or os.path.isdir(backup_images_dir):
                self._write_backup_manifest(
                    backup_images_dir=backup_images_dir,
                    backup_db_filename=os.path.basename(dest_abs),
                    files_meta=new_manifest_files,
                )

            # FASE 4: Poda segura de imagens excluídas do aplicativo (somente pós-commit confirmado!)
            removed_deleted = self._prune_deleted_backup_images(
                expected_subpaths=set(new_manifest_files.keys()),
                backup_images_dir=backup_images_dir,
            )
            img_stats["removed_deleted"] = removed_deleted
            img_stats["images_dir"] = backup_images_dir
            self.last_backup_stats = dict(img_stats)

            # Se for um arquivo gerenciado (backup_diario*.db), aplica a retenção de 7 dias na pasta
            if self._is_managed_backup_file(os.path.basename(dest_abs)):
                settings = self.get_auto_backup_settings()
                retention_days = int(settings.get("retention_days") or self.DEFAULT_RETENTION_DAYS)
                file_dt = self._extract_backup_datetime(dest_abs)
                self.cleanup_old_backups(
                    target_dir=dest_dir,
                    retention_days=retention_days,
                    now=file_dt,
                    keep_file=dest_abs,
                )

            img_summary = ""
            if img_stats["total_images"] > 0 or img_stats["removed_deleted"] > 0:
                img_summary = (
                    f"\n\nImagens (backup incremental): "
                    f"{img_stats['copied_new']} nova(s), "
                    f"{img_stats['copied_modified']} modificada(s), "
                    f"{img_stats['skipped_unchanged']} mantida(s) sem recópia, "
                    f"{img_stats['removed_deleted']} removida(s)."
                )
            return True, f"Backup realizado com sucesso em:\n{destination_file_path}{img_summary}"
        except Exception as e:
            logger.error("Erro ao criar backup do banco de dados e imagens: %s", e)
            # Limpa apenas o arquivo temporário do .db; imagens anteriores do backup ficam 100% preservadas!
            if os.path.exists(tmp_db_path):
                try:
                    os.remove(tmp_db_path)
                except Exception:
                    pass
            return False, f"Falha ao realizar backup: {str(e)}"

    def restore_database_backup(
        self,
        backup_file_path: str,
        backup_images_dir: Optional[str] = None,
    ) -> Tuple[bool, str]:
        """
        Restaura o banco de dados SQLite juntamente com todas as imagens vinculadas
        e preserva integralmente os vínculos e a estrutura de pastas relativas.
        Passos de segurança:
        1. Valida o arquivo SQLite de backup (tabelas obrigatórias);
        2. Verifica se todas as imagens referenciadas pelo backup estão presentes na pasta `images/`;
        3. Cria cópia preventiva do banco atual antes de sobrescrever;
        4. Restaura todas as imagens preservando a estrutura de pastas (cópia atômica);
        5. Restaura o banco SQLite via API nativa, executa migrações, reconstrói/valida vínculos
           e limpa somente ao final eventuais imagens locais obsoletas que não pertencem ao backup.
        """
        if not os.path.isfile(backup_file_path):
            return False, "Arquivo de backup não encontrado."

        # 1. Validação do arquivo de backup SQLite
        try:
            test_conn = sqlite3.connect(backup_file_path)
            cursor = test_conn.cursor()
            cursor.execute("SELECT name FROM sqlite_master WHERE type='table' AND name IN ('users', 'diaries')")
            tables = [row[0] for row in cursor.fetchall()]
            test_conn.close()

            if "users" not in tables or "diaries" not in tables:
                return False, "O arquivo selecionado não é um backup válido do Anotações Inteligente (tabelas ausentes)."
        except Exception as e:
            return False, f"Arquivo corrompido ou formato SQLite inválido: {str(e)}"

        # 2. Pré-verificação das imagens referenciadas pelo backup
        bkp_dir = os.path.dirname(os.path.abspath(backup_file_path))
        src_images_dir = os.path.abspath(backup_images_dir) if backup_images_dir else os.path.join(
            bkp_dir, config.IMAGES_DIR_NAME
        )
        backup_refs = self._collect_snapshot_image_paths(backup_file_path)

        missing_in_backup: List[str] = []
        for rel_path in sorted(backup_refs):
            src_abs = self._resolve_under_dir(src_images_dir, rel_path)
            if not src_abs or not os.path.isfile(src_abs):
                missing_in_backup.append(rel_path)

        if missing_in_backup:
            sample = "\n".join(f"• {p}" for p in missing_in_backup[:5])
            extra = f"\n... e mais {len(missing_in_backup) - 5} imagem(ns)." if len(missing_in_backup) > 5 else ""
            return (
                False,
                "Não foi possível restaurar o backup porque imagens vinculadas às notas estão ausentes na pasta "
                f"'{config.IMAGES_DIR_NAME}' ao lado do arquivo de backup:\n\n{sample}{extra}\n\n"
                "Certifique-se de manter a pasta 'images' junto ao arquivo .db do backup.",
            )

        # 3. Cópia preventiva de segurança do banco atual
        if os.path.exists(self.db_path):
            safety_copy = f"{self.db_path}.safety_{int(sqlite3.sqlite_version_info[0])}.bak"
            try:
                shutil.copy2(self.db_path, safety_copy)
            except Exception as e:
                logger.warning("Não foi possível criar cópia preventiva de segurança: %s", e)

        # 4. Restauração das imagens preservando a estrutura relativa de pastas (sem apagar atuais ainda)
        restored_count = 0
        skipped_existing = 0
        try:
            if backup_refs:
                os.makedirs(self.images_dir, exist_ok=True)
            for rel_path in sorted(backup_refs):
                src_abs = self._resolve_under_dir(src_images_dir, rel_path)
                dest_abs = self._resolve_under_dir(self.images_dir, rel_path)
                if not src_abs or not dest_abs:
                    raise IOError(f"Caminho de imagem inválido durante restauração: {rel_path}")

                need_copy = True
                if os.path.isfile(dest_abs):
                    try:
                        if os.path.getsize(src_abs) == os.path.getsize(dest_abs):
                            if compute_sha256_file(src_abs) == compute_sha256_file(dest_abs):
                                need_copy = False
                    except Exception:
                        need_copy = True

                if need_copy:
                    self._copy_file_atomic(src_abs, dest_abs)
                    restored_count += 1
                else:
                    skipped_existing += 1

            # 5. Restauração atômica do banco SQLite
            backup_conn = sqlite3.connect(backup_file_path)
            target_conn = get_connection(self.db_path)
            try:
                backup_conn.backup(target_conn)
            finally:
                target_conn.close()
                backup_conn.close()

            from database.connection import reset_connection_cache
            reset_connection_cache(self.db_path)

            from database.migrations import init_db
            init_db(self.db_path)

            # Reconstrói vínculos, limpa imagens locais antigas que não existem no backup e valida integridade
            img_svc = ImageService(db_path=self.db_path, images_dir=self.images_dir)
            img_svc.rebuild_all_links_from_notes()
            cleanup_info = img_svc.cleanup_unlinked_images(clean_orphan_files=True)
            all_present, missing_after = img_svc.verify_all_linked_images_present()

            self.last_restore_stats = {
                "restored_images": restored_count,
                "skipped_existing": skipped_existing,
                "total_images": len(backup_refs),
                "removed_obsolete": cleanup_info.get("removed_files", 0),
                "missing_images": missing_after,
            }

            if not all_present:
                return (
                    False,
                    f"Banco restaurado, mas {len(missing_after)} imagem(ns) vinculada(s) não foram localizadas após a restauração.",
                )

            if backup_refs:
                return (
                    True,
                    "Banco de dados e imagens restaurados com sucesso!\n"
                    f"({len(backup_refs)} imagem(ns) vinculada(s) verificada(s): "
                    f"{restored_count} restaurada(s), {skipped_existing} já idêntica(s).)",
                )
            return True, "Banco de dados restaurado com sucesso!"
        except Exception as e:
            logger.error("Erro durante a restauração do banco e imagens: %s", e)
            return False, f"Erro ao restaurar banco de dados: {str(e)}"

    def export_entry_to_txt(self, entry: DiaryEntry, target_file_path: str) -> Tuple[bool, str]:
        """
        Exporta uma única anotação do diário para um arquivo TXT formatado em UTF-8.
        """
        try:
            os.makedirs(os.path.dirname(os.path.abspath(target_file_path)), exist_ok=True)
            data_formatada = format_date_br(entry.entry_date)
            autor = entry.author_name or "Usuário"

            header = (
                f"====================================================\n"
                f"ANOTAÇÕES INTELIGENTE - {data_formatada}\n"
                f"Autor: {autor}\n"
                f"Última alteração: {entry.updated_at}\n"
                f"====================================================\n\n"
            )

            with open(target_file_path, "w", encoding="utf-8") as f:
                f.write(header)
                f.write(entry.content)

            return True, f"Anotação exportada com sucesso para:\n{target_file_path}"
        except Exception as e:
            return False, f"Erro ao exportar anotação: {str(e)}"

    def export_entries_to_folder(self, entries: List[DiaryEntry], target_dir: str) -> Tuple[int, int, str]:
        """
        Exporta múltiplas anotações para uma pasta, nomeando cada arquivo como 'DD MM AAAA.txt'.
        Retorna (exportados, erros, mensagem).
        """
        if not os.path.isdir(target_dir):
            try:
                os.makedirs(target_dir, exist_ok=True)
            except Exception as e:
                return 0, len(entries), f"Pasta de destino inválida: {str(e)}"

        exported = 0
        errors = 0

        for entry in entries:
            # Formato do nome: DD MM AAAA.txt
            parts = entry.entry_date.split("-")
            if len(parts) == 3:
                filename = f"{parts[2]} {parts[1]} {parts[0]}.txt"
            else:
                filename = f"{entry.entry_date}.txt"

            target_path = os.path.join(target_dir, filename)
            try:
                with open(target_path, "w", encoding="utf-8") as f:
                    f.write(entry.content)
                exported += 1
            except Exception:
                errors += 1

        return exported, errors, f"{exported} anotações exportadas com sucesso ({errors} erros)."

    def export_search_results_to_csv(self, search_results: List[Dict[str, Any]], target_csv_path: str) -> Tuple[bool, str]:
        """
        Exporta a lista de resultados da pesquisa avançada para um arquivo CSV formatado,
        utilizando UTF-8 com BOM (utf-8-sig) para compatibilidade perfeita com o Microsoft Excel.
        """
        try:
            os.makedirs(os.path.dirname(os.path.abspath(target_csv_path)), exist_ok=True)

            with open(target_csv_path, "w", newline="", encoding="utf-8-sig") as csvfile:
                fieldnames = [
                    "Origem",
                    "Título / Pasta",
                    "Data",
                    "Usuário",
                    "Nome Completo",
                    "Trecho Encontrado",
                    "Última Alteração",
                    "Conteúdo Completo",
                ]
                writer = csv.DictWriter(csvfile, fieldnames=fieldnames, delimiter=";")
                writer.writeheader()

                for item in search_results:
                    is_note = item.get("source_type") == "note"
                    origin_label = "Pasta e Arquivos" if is_note else "Diário"
                    title_or_folder = (
                        f"{item.get('folder_path', 'Raiz')} / {item.get('title', '')}"
                        if is_note
                        else f"Diário ({format_date_br(item.get('entry_date', ''))})"
                    )
                    writer.writerow({
                        "Origem": origin_label,
                        "Título / Pasta": title_or_folder,
                        "Data": format_date_br(item.get("entry_date", "")),
                        "Usuário": item.get("username", ""),
                        "Nome Completo": item.get("full_name", ""),
                        "Trecho Encontrado": item.get("snippet", ""),
                        "Última Alteração": item.get("updated_at", ""),
                        "Conteúdo Completo": item.get("content", "").replace("\r\n", " ").replace("\n", " "),
                    })

            return True, f"Resultados exportados para CSV com sucesso em:\n{target_csv_path}"
        except Exception as e:
            return False, f"Erro ao exportar CSV: {str(e)}"
