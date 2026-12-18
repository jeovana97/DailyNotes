"""
Serviço de Gerenciamento de Configurações Visuais e de Perfil do Aplicativo.

Persiste e carrega as preferências por usuário na tabela SQLite `CONFIGURACOES`,
garantindo:
- Um único registro por usuário (UPSERT seguro via UNIQUE(USER_ID), sem duplicações)
- Migração/criação automática da tabela sem afetar anotações ou demais dados
- Sincronização retrocompatível com `users.theme_preference` ('light' / 'dark')
- Restauração de padrões visuais sem apagar anotações, tarefas, dicionário ou backups.
"""

from dataclasses import dataclass
import logging
from typing import Any, Dict, Optional, Tuple

import config
from database.connection import get_connection
from database.schema import CREATE_CONFIGURACOES_INDEXES, CREATE_CONFIGURACOES_TABLE
from utils.date_utils import get_current_timestamp
from utils.theme_manager import (
    DEFAULT_VISUAL_SETTINGS,
    get_theme_preset,
    normalize_theme_key,
    resolve_appearance_mode,
    sanitize_visual_settings,
    validate_profile_photo_path,
)

logger = logging.getLogger(__name__)


@dataclass
class AppSettings:
    """Modelo de configurações visuais e de perfil armazenadas na tabela CONFIGURACOES."""

    id: Optional[int] = None
    user_id: int = 0
    tema: str = "claro"
    cor_fundo: str = DEFAULT_VISUAL_SETTINGS["cor_fundo"]
    cor_painel: str = DEFAULT_VISUAL_SETTINGS["cor_painel"]
    cor_menu: str = DEFAULT_VISUAL_SETTINGS["cor_menu"]
    cor_botao: str = DEFAULT_VISUAL_SETTINGS["cor_botao"]
    cor_texto: str = DEFAULT_VISUAL_SETTINGS["cor_texto"]
    cor_destaque: str = DEFAULT_VISUAL_SETTINGS["cor_destaque"]
    cor_borda: str = DEFAULT_VISUAL_SETTINGS["cor_borda"]
    fonte_geral: str = DEFAULT_VISUAL_SETTINGS["fonte_geral"]
    tamanho_fonte: int = DEFAULT_VISUAL_SETTINGS["tamanho_fonte"]
    estilo_fonte_geral: str = DEFAULT_VISUAL_SETTINGS["estilo_fonte_geral"]
    fonte_anotacao: str = DEFAULT_VISUAL_SETTINGS["fonte_anotacao"]
    tamanho_fonte_anotacao: int = DEFAULT_VISUAL_SETTINGS["tamanho_fonte_anotacao"]
    estilo_fonte_anotacao: str = DEFAULT_VISUAL_SETTINGS["estilo_fonte_anotacao"]
    tamanho_fonte_menu: int = DEFAULT_VISUAL_SETTINGS["tamanho_fonte_menu"]
    foto_perfil: str = ""
    menu_recolhido: bool = False
    data_alteracao: str = ""

    def to_dict(self) -> Dict[str, Any]:
        return {
            "id": self.id,
            "user_id": self.user_id,
            "tema": self.tema,
            "cor_fundo": self.cor_fundo,
            "cor_painel": self.cor_painel,
            "cor_menu": self.cor_menu,
            "cor_botao": self.cor_botao,
            "cor_texto": self.cor_texto,
            "cor_destaque": self.cor_destaque,
            "cor_borda": self.cor_borda,
            "fonte_geral": self.fonte_geral,
            "tamanho_fonte": self.tamanho_fonte,
            "estilo_fonte_geral": self.estilo_fonte_geral,
            "fonte_anotacao": self.fonte_anotacao,
            "tamanho_fonte_anotacao": self.tamanho_fonte_anotacao,
            "estilo_fonte_anotacao": self.estilo_fonte_anotacao,
            "tamanho_fonte_menu": self.tamanho_fonte_menu,
            "foto_perfil": self.foto_perfil,
            "menu_recolhido": bool(self.menu_recolhido),
            "data_alteracao": self.data_alteracao,
        }

    @classmethod
    def from_dict(cls, data: Dict[str, Any], user_id: int = 0) -> "AppSettings":
        clean = sanitize_visual_settings(data)
        return cls(
            id=data.get("id"),
            user_id=int(data.get("user_id") or user_id or 0),
            tema=clean["tema"],
            cor_fundo=clean["cor_fundo"],
            cor_painel=clean["cor_painel"],
            cor_menu=clean["cor_menu"],
            cor_botao=clean["cor_botao"],
            cor_texto=clean["cor_texto"],
            cor_destaque=clean["cor_destaque"],
            cor_borda=clean["cor_borda"],
            fonte_geral=clean["fonte_geral"],
            tamanho_fonte=clean["tamanho_fonte"],
            estilo_fonte_geral=clean["estilo_fonte_geral"],
            fonte_anotacao=clean["fonte_anotacao"],
            tamanho_fonte_anotacao=clean["tamanho_fonte_anotacao"],
            estilo_fonte_anotacao=clean["estilo_fonte_anotacao"],
            tamanho_fonte_menu=clean["tamanho_fonte_menu"],
            foto_perfil=clean["foto_perfil"],
            menu_recolhido=bool(data.get("menu_recolhido", False)),
            data_alteracao=str(data.get("data_alteracao") or ""),
        )


class SettingsService:
    """Gerencia leitura, gravação e restauração das preferências na tabela CONFIGURACOES."""

    def __init__(self, db_path: Optional[str] = None):
        self.db_path = db_path or config.DB_PATH
        self._ensure_table()

    def _ensure_table(self) -> None:
        try:
            conn = get_connection(self.db_path)
            try:
                with conn:
                    conn.execute(CREATE_CONFIGURACOES_TABLE)
                    existing_cols = {
                        row["name"].upper()
                        for row in conn.execute("PRAGMA table_info(CONFIGURACOES)").fetchall()
                    }
                    if "MENU_RECOLHIDO" not in existing_cols:
                        conn.execute(
                            "ALTER TABLE CONFIGURACOES ADD COLUMN MENU_RECOLHIDO INTEGER NOT NULL DEFAULT 0"
                        )
                    for stmt in CREATE_CONFIGURACOES_INDEXES.strip().split(";"):
                        s = stmt.strip()
                        if s:
                            conn.execute(s)
            finally:
                conn.close()
        except Exception as e:
            logger.warning("Aviso ao verificar tabela CONFIGURACOES: %s", e)

    @staticmethod
    def _row_to_settings(row) -> AppSettings:
        keys = set(row.keys())

        def _val(col: str, default: Any) -> Any:
            if col in keys and row[col] is not None:
                return row[col]
            low = col.lower()
            if low in keys and row[low] is not None:
                return row[low]
            return default

        raw = {
            "id": _val("ID", None),
            "user_id": _val("USER_ID", 0),
            "tema": _val("TEMA", DEFAULT_VISUAL_SETTINGS["tema"]),
            "cor_fundo": _val("COR_FUNDO", DEFAULT_VISUAL_SETTINGS["cor_fundo"]),
            "cor_painel": _val("COR_PAINEL", DEFAULT_VISUAL_SETTINGS["cor_painel"]),
            "cor_menu": _val("COR_MENU", DEFAULT_VISUAL_SETTINGS["cor_menu"]),
            "cor_botao": _val("COR_BOTAO", DEFAULT_VISUAL_SETTINGS["cor_botao"]),
            "cor_texto": _val("COR_TEXTO", DEFAULT_VISUAL_SETTINGS["cor_texto"]),
            "cor_destaque": _val("COR_DESTAQUE", DEFAULT_VISUAL_SETTINGS["cor_destaque"]),
            "cor_borda": _val("COR_BORDA", DEFAULT_VISUAL_SETTINGS["cor_borda"]),
            "fonte_geral": _val("FONTE_GERAL", DEFAULT_VISUAL_SETTINGS["fonte_geral"]),
            "tamanho_fonte": _val("TAMANHO_FONTE", DEFAULT_VISUAL_SETTINGS["tamanho_fonte"]),
            "estilo_fonte_geral": _val(
                "ESTILO_FONTE_GERAL", DEFAULT_VISUAL_SETTINGS["estilo_fonte_geral"]
            ),
            "fonte_anotacao": _val("FONTE_ANOTACAO", DEFAULT_VISUAL_SETTINGS["fonte_anotacao"]),
            "tamanho_fonte_anotacao": _val(
                "TAMANHO_FONTE_ANOTACAO", DEFAULT_VISUAL_SETTINGS["tamanho_fonte_anotacao"]
            ),
            "estilo_fonte_anotacao": _val(
                "ESTILO_FONTE_ANOTACAO", DEFAULT_VISUAL_SETTINGS["estilo_fonte_anotacao"]
            ),
            "tamanho_fonte_menu": _val(
                "TAMANHO_FONTE_MENU", DEFAULT_VISUAL_SETTINGS["tamanho_fonte_menu"]
            ),
            "foto_perfil": _val("FOTO_PERFIL", ""),
            "menu_recolhido": bool(int(_val("MENU_RECOLHIDO", 0) or 0)),
            "data_alteracao": _val("DATA_ALTERACAO", ""),
        }
        return AppSettings.from_dict(raw)

    def get_settings(
        self,
        user_id: int,
        fallback_theme_preference: Optional[str] = None,
    ) -> AppSettings:
        """
        Carrega as configurações do usuário a partir da tabela CONFIGURACOES.
        Se ainda não existir registro, retorna um objeto padrão (respeitando eventual
        `theme_preference` legado do usuário para não surpreendê-lo).
        """
        try:
            conn = get_connection(self.db_path)
            try:
                row = conn.execute(
                    "SELECT * FROM CONFIGURACOES WHERE USER_ID = ?",
                    (int(user_id),),
                ).fetchone()
                if row is not None:
                    return self._row_to_settings(row)
            finally:
                conn.close()
        except Exception as e:
            logger.warning("Erro ao carregar configurações do usuário %s: %s", user_id, e)

        base = dict(DEFAULT_VISUAL_SETTINGS)
        if fallback_theme_preference:
            legacy_key = normalize_theme_key(fallback_theme_preference)
            preset = get_theme_preset(legacy_key)
            base["tema"] = legacy_key
            base.update({k: v for k, v in preset.items() if k.startswith("cor_")})
        return AppSettings.from_dict(base, user_id=int(user_id))

    def get_last_saved_settings(self) -> Optional[AppSettings]:
        """
        Retorna a configuração mais recentemente alterada para carregamento automático
        na inicialização do aplicativo (antes mesmo do login).
        """
        try:
            conn = get_connection(self.db_path)
            try:
                row = conn.execute(
                    "SELECT * FROM CONFIGURACOES ORDER BY DATA_ALTERACAO DESC, ID DESC LIMIT 1"
                ).fetchone()
                if row is not None:
                    return self._row_to_settings(row)
            finally:
                conn.close()
        except Exception as e:
            logger.warning("Erro ao carregar última configuração salva: %s", e)
        return None

    def save_settings(
        self,
        user_id: int,
        settings_data: Dict[str, Any],
        validate_photo: bool = True,
    ) -> Tuple[bool, str, Optional[AppSettings]]:
        """
        Salva (INSERT ou UPDATE atômico sem duplicação) as configurações do usuário
        na tabela CONFIGURACOES e sincroniza `users.theme_preference`.
        """
        clean = sanitize_visual_settings(settings_data)
        if validate_photo and clean["foto_perfil"]:
            ok_photo, err_photo = validate_profile_photo_path(clean["foto_perfil"])
            if not ok_photo:
                return False, err_photo, None

        now_ts = get_current_timestamp()
        appearance = resolve_appearance_mode(clean)
        has_explicit_sidebar = (
            "menu_recolhido" in settings_data and settings_data["menu_recolhido"] is not None
        )
        sidebar_val = 1 if (has_explicit_sidebar and bool(settings_data["menu_recolhido"])) else 0

        try:
            conn = get_connection(self.db_path)
            try:
                with conn:
                    # Quando `menu_recolhido` não é informado no dicionário (ex.: tela de Configurações
                    # salvando apenas aparência/fontes/foto), preserva a preferência atual do usuário.
                    if not has_explicit_sidebar:
                        cur_row = conn.execute(
                            "SELECT MENU_RECOLHIDO FROM CONFIGURACOES WHERE USER_ID = ?",
                            (int(user_id),),
                        ).fetchone()
                        if cur_row is not None and cur_row["MENU_RECOLHIDO"] is not None:
                            sidebar_val = 1 if int(cur_row["MENU_RECOLHIDO"]) else 0

                    conn.execute(
                        """
                        INSERT INTO CONFIGURACOES (
                            USER_ID, TEMA, COR_FUNDO, COR_PAINEL, COR_MENU, COR_BOTAO,
                            COR_TEXTO, COR_DESTAQUE, COR_BORDA,
                            FONTE_GERAL, TAMANHO_FONTE, ESTILO_FONTE_GERAL,
                            FONTE_ANOTACAO, TAMANHO_FONTE_ANOTACAO, ESTILO_FONTE_ANOTACAO,
                            TAMANHO_FONTE_MENU, FOTO_PERFIL, MENU_RECOLHIDO, DATA_ALTERACAO
                        )
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                        ON CONFLICT(USER_ID) DO UPDATE SET
                            TEMA = excluded.TEMA,
                            COR_FUNDO = excluded.COR_FUNDO,
                            COR_PAINEL = excluded.COR_PAINEL,
                            COR_MENU = excluded.COR_MENU,
                            COR_BOTAO = excluded.COR_BOTAO,
                            COR_TEXTO = excluded.COR_TEXTO,
                            COR_DESTAQUE = excluded.COR_DESTAQUE,
                            COR_BORDA = excluded.COR_BORDA,
                            FONTE_GERAL = excluded.FONTE_GERAL,
                            TAMANHO_FONTE = excluded.TAMANHO_FONTE,
                            ESTILO_FONTE_GERAL = excluded.ESTILO_FONTE_GERAL,
                            FONTE_ANOTACAO = excluded.FONTE_ANOTACAO,
                            TAMANHO_FONTE_ANOTACAO = excluded.TAMANHO_FONTE_ANOTACAO,
                            ESTILO_FONTE_ANOTACAO = excluded.ESTILO_FONTE_ANOTACAO,
                            TAMANHO_FONTE_MENU = excluded.TAMANHO_FONTE_MENU,
                            FOTO_PERFIL = excluded.FOTO_PERFIL,
                            MENU_RECOLHIDO = excluded.MENU_RECOLHIDO,
                            DATA_ALTERACAO = excluded.DATA_ALTERACAO
                        """,
                        (
                            int(user_id),
                            clean["tema"],
                            clean["cor_fundo"],
                            clean["cor_painel"],
                            clean["cor_menu"],
                            clean["cor_botao"],
                            clean["cor_texto"],
                            clean["cor_destaque"],
                            clean["cor_borda"],
                            clean["fonte_geral"],
                            int(clean["tamanho_fonte"]),
                            clean["estilo_fonte_geral"],
                            clean["fonte_anotacao"],
                            int(clean["tamanho_fonte_anotacao"]),
                            clean["estilo_fonte_anotacao"],
                            int(clean["tamanho_fonte_menu"]),
                            clean["foto_perfil"],
                            sidebar_val,
                            now_ts,
                        ),
                    )
                    # Sincroniza coluna legada `users.theme_preference` ('light' ou 'dark')
                    conn.execute(
                        "UPDATE users SET theme_preference = ?, updated_at = ? WHERE id = ?",
                        (appearance, now_ts, int(user_id)),
                    )
                saved_row = conn.execute(
                    "SELECT * FROM CONFIGURACOES WHERE USER_ID = ?",
                    (int(user_id),),
                ).fetchone()
                saved = self._row_to_settings(saved_row) if saved_row else AppSettings.from_dict(clean, user_id=int(user_id))
                return True, "Configurações salvas com sucesso!", saved
            finally:
                conn.close()
        except Exception as e:
            logger.error("Erro ao salvar configurações do usuário %s: %s", user_id, e)
            return False, f"Erro ao salvar configurações no banco de dados:\n{e}", None

    def reset_to_defaults(
        self,
        user_id: int,
        keep_profile_photo: bool = False,
    ) -> Tuple[bool, str, Optional[AppSettings]]:
        """
        Restaura SOMENTE as configurações visuais do usuário para o padrão (tema Claro),
        sem apagar anotações, pastas, tarefas, dicionário ou backups.
        """
        defaults = dict(DEFAULT_VISUAL_SETTINGS)
        if keep_profile_photo:
            current = self.get_settings(user_id)
            defaults["foto_perfil"] = current.foto_perfil
        return self.save_settings(user_id, defaults, validate_photo=False)

    def sync_quick_theme_switch(self, user_id: int, light_or_dark: str) -> Optional[AppSettings]:
        """
        Atualiza o tema quando o usuário usa o interruptor rápido Claro/Escuro na barra lateral,
        preservando fontes e foto de perfil já configuradas.
        """
        target_key = "light" if str(light_or_dark).strip().lower() == "light" else "dark"
        theme_key = "claro" if target_key == "light" else "escuro"
        current = self.get_settings(user_id, fallback_theme_preference=target_key).to_dict()
        preset = get_theme_preset(theme_key)
        current["tema"] = theme_key
        for k, v in preset.items():
            if k.startswith("cor_"):
                current[k] = v
        ok, _msg, saved = self.save_settings(user_id, current, validate_photo=False)
        return saved if ok else None

    def save_sidebar_collapsed(
        self,
        user_id: int,
        collapsed: bool,
        fallback_theme_preference: Optional[str] = None,
    ) -> bool:
        """
        Persiste imediatamente o estado de recolhimento do menu lateral para `user_id`
        na tabela CONFIGURACOES (sem duplicar registros e preservando todas as demais preferências).
        """
        val = 1 if bool(collapsed) else 0
        now_ts = get_current_timestamp()
        try:
            conn = get_connection(self.db_path)
            try:
                with conn:
                    cur = conn.execute(
                        "UPDATE CONFIGURACOES SET MENU_RECOLHIDO = ?, DATA_ALTERACAO = ? WHERE USER_ID = ?",
                        (val, now_ts, int(user_id)),
                    )
                    if cur.rowcount > 0:
                        return True
            finally:
                conn.close()

            # Usuário ainda não tinha linha em CONFIGURACOES: cria registro único com o estado atual
            base = self.get_settings(
                user_id, fallback_theme_preference=fallback_theme_preference
            ).to_dict()
            base["menu_recolhido"] = bool(collapsed)
            ok, _msg, _saved = self.save_settings(user_id, base, validate_photo=False)
            return ok
        except Exception as e:
            logger.error("Erro ao salvar estado do menu lateral do usuário %s: %s", user_id, e)
            return False

    def count_records_for_user(self, user_id: int) -> int:
        """Retorna quantos registros existem em CONFIGURACOES para `user_id` (sempre 0 ou 1)."""
        conn = get_connection(self.db_path)
        try:
            row = conn.execute(
                "SELECT COUNT(*) AS cnt FROM CONFIGURACOES WHERE USER_ID = ?",
                (int(user_id),),
            ).fetchone()
            return int(row["cnt"]) if row else 0
        finally:
            conn.close()
