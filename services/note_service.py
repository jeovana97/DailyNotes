import os
import logging
from typing import Optional, List, Dict, Tuple, Set
from database.connection import get_connection, get_db
from models.note import NoteFolder, NoteItem
from services.image_service import ImageService, extract_image_specs_from_formatting
from utils.date_utils import get_current_timestamp
from utils.text_utils import normalize_text

logger = logging.getLogger(__name__)


class NoteService:
    """
    Serviço responsável pelo gerenciamento de Notas Rápidas / Notas Salvas e sua
    organização hierárquica em Pastas e Subpastas.
    - Independente das datas do diário
    - Isolado da Pesquisa Avançada do diário
    - Permite pesquisa dedicada pelo nome (título) da nota salva
    """

    def __init__(self, db_path: Optional[str] = None):
        self.db_path = db_path

    # =========================================================================
    # Gerenciamento de Pastas e Subpastas
    # =========================================================================

    def get_folder(self, user_id: int, folder_id: int) -> Optional[NoteFolder]:
        """Recupera uma pasta pelo ID garantindo que pertença ao usuário."""
        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute(
                "SELECT * FROM note_folders WHERE id = ? AND user_id = ?",
                (folder_id, user_id),
            )
            row = cursor.fetchone()
            return NoteFolder.from_row(row) if row else None
        finally:
            conn.close()

    def list_folders(self, user_id: int) -> List[NoteFolder]:
        """Lista todas as pastas e subpastas do usuário em ordem alfabética determinística."""
        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute(
                """
                SELECT * FROM note_folders
                WHERE user_id = ?
                ORDER BY name_normalized ASC, name ASC, id ASC
                """,
                (user_id,),
            )
            return [NoteFolder.from_row(r) for r in cursor.fetchall()]
        finally:
            conn.close()

    def create_folder(
        self,
        user_id: int,
        name: str,
        parent_id: Optional[int] = None,
    ) -> NoteFolder:
        """
        Cria uma pasta na raiz (parent_id=None) ou uma subpasta dentro de outra pasta.
        """
        clean_name = (name or "").strip()
        if not clean_name:
            raise ValueError("O nome da pasta não pode estar vazio.")

        norm_name = normalize_text(clean_name)
        now = get_current_timestamp()

        with get_db(self.db_path) as conn:
            cursor = conn.cursor()

            if parent_id is not None:
                cursor.execute(
                    "SELECT id FROM note_folders WHERE id = ? AND user_id = ?",
                    (parent_id, user_id),
                )
                if not cursor.fetchone():
                    raise ValueError("Pasta pai não encontrada.")

            # Verifica duplicidade no mesmo nível
            if parent_id is None:
                cursor.execute(
                    """
                    SELECT id FROM note_folders
                    WHERE user_id = ? AND parent_id IS NULL AND name_normalized = ?
                    """,
                    (user_id, norm_name),
                )
            else:
                cursor.execute(
                    """
                    SELECT id FROM note_folders
                    WHERE user_id = ? AND parent_id = ? AND name_normalized = ?
                    """,
                    (user_id, parent_id, norm_name),
                )

            if cursor.fetchone():
                raise ValueError(f"Já existe uma pasta chamada '{clean_name}' neste local.")

            cursor.execute(
                """
                INSERT INTO note_folders (user_id, parent_id, name, name_normalized, created_at, updated_at)
                VALUES (?, ?, ?, ?, ?, ?)
                """,
                (user_id, parent_id, clean_name, norm_name, now, now),
            )
            folder_id = cursor.lastrowid

        created = self.get_folder(user_id, folder_id)
        if not created:
            raise RuntimeError("Erro ao recuperar pasta após criação.")
        return created

    def rename_folder(self, user_id: int, folder_id: int, new_name: str) -> NoteFolder:
        """Renomeia uma pasta ou subpasta existente."""
        clean_name = (new_name or "").strip()
        if not clean_name:
            raise ValueError("O nome da pasta não pode estar vazio.")

        folder = self.get_folder(user_id, folder_id)
        if not folder:
            raise ValueError("Pasta não encontrada.")

        norm_name = normalize_text(clean_name)
        now = get_current_timestamp()

        with get_db(self.db_path) as conn:
            cursor = conn.cursor()
            if folder.parent_id is None:
                cursor.execute(
                    """
                    SELECT id FROM note_folders
                    WHERE user_id = ? AND parent_id IS NULL AND name_normalized = ? AND id != ?
                    """,
                    (user_id, norm_name, folder_id),
                )
            else:
                cursor.execute(
                    """
                    SELECT id FROM note_folders
                    WHERE user_id = ? AND parent_id = ? AND name_normalized = ? AND id != ?
                    """,
                    (user_id, folder.parent_id, norm_name, folder_id),
                )

            if cursor.fetchone():
                raise ValueError(f"Já existe outra pasta chamada '{clean_name}' neste local.")

            cursor.execute(
                """
                UPDATE note_folders
                SET name = ?, name_normalized = ?, updated_at = ?
                WHERE id = ? AND user_id = ?
                """,
                (clean_name, norm_name, now, folder_id, user_id),
            )

        updated = self.get_folder(user_id, folder_id)
        if not updated:
            raise RuntimeError("Falha ao atualizar pasta.")
        return updated

    @staticmethod
    def _collect_descendant_ids(
        folders: List[NoteFolder], folder_id: int
    ) -> Set[int]:
        """Calcula todos os IDs descendentes de uma pasta a partir da lista já carregada."""
        children_map: Dict[Optional[int], List[int]] = {}
        for f in folders:
            if f.id is not None:
                children_map.setdefault(f.parent_id, []).append(f.id)

        descendants: Set[int] = set()
        stack = list(children_map.get(folder_id, []))
        while stack:
            cid = stack.pop()
            if cid not in descendants:
                descendants.add(cid)
                stack.extend(children_map.get(cid, []))
        return descendants

    @staticmethod
    def _build_path_map_from_folders(folders: List[NoteFolder]) -> Dict[int, str]:
        """Constrói o mapa {folder_id: 'Pasta / Subpasta'} estritamente pelos IDs."""
        by_id: Dict[int, NoteFolder] = {f.id: f for f in folders if f.id is not None}
        path_map: Dict[int, str] = {}

        for fid in by_id:
            parts: List[str] = []
            curr_id: Optional[int] = fid
            visited: Set[int] = set()
            while curr_id is not None and curr_id in by_id and curr_id not in visited:
                visited.add(curr_id)
                f_obj = by_id[curr_id]
                parts.append(f_obj.name)
                curr_id = f_obj.parent_id
            parts.reverse()
            path_map[fid] = " / ".join(parts)

        return path_map

    def get_descendant_folder_ids(self, user_id: int, folder_id: int) -> Set[int]:
        """Retorna o conjunto de IDs de todas as subpastas descendentes de uma pasta."""
        all_folders = self.list_folders(user_id)
        return self._collect_descendant_ids(all_folders, folder_id)

    def update_folder(
        self,
        user_id: int,
        folder_id: int,
        new_name: str,
        new_parent_id: Optional[int],
    ) -> NoteFolder:
        """
        Atualiza nome e/ou localização (pasta pai) de uma pasta em uma única transação atômica.
        - Identifica origem e destino estritamente por ID (folder_id / new_parent_id).
        - Permite mover uma pasta para dentro de outra pasta que possua o mesmo nome
          (ex.: 'Fiscal' -> dentro de 'Clientes / Fiscal'), preservando ambas como pastas distintas.
        - Nunca transfere ou altera notas vinculadas (notes.folder_id permanece intacto) nem
          desmonta subpastas filhas da pasta movida.
        """
        clean_name = (new_name or "").strip()
        if not clean_name:
            raise ValueError("O nome da pasta não pode estar vazio.")

        if new_parent_id == folder_id:
            raise ValueError("Uma pasta não pode ser movida para dentro de si mesma.")

        norm_name = normalize_text(clean_name)
        now = get_current_timestamp()

        with get_db(self.db_path) as conn:
            cursor = conn.cursor()
            cursor.execute(
                """
                SELECT * FROM note_folders
                WHERE user_id = ?
                ORDER BY name_normalized ASC, name ASC, id ASC
                """,
                (user_id,),
            )
            all_folders = [NoteFolder.from_row(r) for r in cursor.fetchall()]
            by_id: Dict[int, NoteFolder] = {f.id: f for f in all_folders if f.id is not None}

            folder = by_id.get(folder_id)
            if not folder:
                raise ValueError("Pasta não encontrada.")

            if new_parent_id is not None:
                if new_parent_id not in by_id:
                    raise ValueError("Pasta de destino não encontrada.")

                descendants = self._collect_descendant_ids(all_folders, folder_id)
                if new_parent_id in descendants:
                    raise ValueError(
                        "Não é possível mover uma pasta para dentro de uma de suas subpastas."
                    )

            # Verifica duplicidade de irmãs APENAS no nível do destino final (mesmo parent_id),
            # jamais confundindo com o nome da própria pasta pai de destino.
            if new_parent_id is None:
                cursor.execute(
                    """
                    SELECT id FROM note_folders
                    WHERE user_id = ? AND parent_id IS NULL AND name_normalized = ? AND id != ?
                    """,
                    (user_id, norm_name, folder_id),
                )
            else:
                cursor.execute(
                    """
                    SELECT id FROM note_folders
                    WHERE user_id = ? AND parent_id = ? AND name_normalized = ? AND id != ?
                    """,
                    (user_id, new_parent_id, norm_name, folder_id),
                )

            if cursor.fetchone():
                if new_parent_id is None:
                    raise ValueError(f"Já existe uma pasta chamada '{clean_name}' na Raiz.")
                path_map = self._build_path_map_from_folders(all_folders)
                dest_path = path_map.get(new_parent_id, "")
                raise ValueError(f"Já existe uma pasta chamada '{clean_name}' em '{dest_path}'.")

            cursor.execute(
                """
                UPDATE note_folders
                SET name = ?, name_normalized = ?, parent_id = ?, updated_at = ?
                WHERE id = ? AND user_id = ?
                """,
                (clean_name, norm_name, new_parent_id, now, folder_id, user_id),
            )

        updated = self.get_folder(user_id, folder_id)
        if not updated:
            raise RuntimeError("Falha ao atualizar pasta.")
        return updated

    def move_folder(
        self,
        user_id: int,
        folder_id: int,
        new_parent_id: Optional[int],
    ) -> NoteFolder:
        """
        Move uma pasta para outra pasta pai (ou para a raiz se new_parent_id=None),
        preservando integralmente suas notas e subpastas vinculadas pelo ID da pasta.
        """
        folder = self.get_folder(user_id, folder_id)
        if not folder:
            raise ValueError("Pasta não encontrada.")
        return self.update_folder(
            user_id=user_id,
            folder_id=folder_id,
            new_name=folder.name,
            new_parent_id=new_parent_id,
        )

    def set_folder_ignore_in_search(
        self,
        user_id: int,
        folder_id: int,
        ignore: bool,
        include_subfolders: bool = False,
    ) -> Tuple[NoteFolder, List[int]]:
        """
        Define se as notas desta pasta devem ser ignoradas na Pesquisa Avançada.
        - Identifica a pasta estritamente pelo seu ID (evita conflitos entre pastas com nomes iguais).
        - Se `include_subfolders=True`, aplica o mesmo estado também a todas as subpastas descendentes
          em uma única transação atômica.
        - Se `include_subfolders=False`, altera exclusivamente a pasta informada, preservando
          a configuração individual já definida em cada subpasta.
        Retorna `(pasta_atualizada, lista_de_ids_afetados)`.
        """
        flag_val = 1 if bool(ignore) else 0
        now = get_current_timestamp()

        with get_db(self.db_path) as conn:
            cursor = conn.cursor()
            # Garante retrocompatibilidade caso o banco ainda não tenha passado por init_db()
            cols = {
                row["name"]
                for row in cursor.execute("PRAGMA table_info(note_folders)").fetchall()
            }
            if "ignore_in_search" not in cols:
                cursor.execute(
                    "ALTER TABLE note_folders ADD COLUMN ignore_in_search INTEGER NOT NULL DEFAULT 0"
                )

            cursor.execute(
                "SELECT * FROM note_folders WHERE user_id = ?",
                (user_id,),
            )
            all_folders = [NoteFolder.from_row(r) for r in cursor.fetchall()]
            by_id: Dict[int, NoteFolder] = {
                f.id: f for f in all_folders if f.id is not None
            }
            if folder_id not in by_id:
                raise ValueError("Pasta não encontrada.")

            target_ids: List[int] = [folder_id]
            if include_subfolders:
                descendants = self._collect_descendant_ids(all_folders, folder_id)
                target_ids.extend(sorted(descendants))

            placeholders = ",".join("?" for _ in target_ids)
            cursor.execute(
                f"""
                UPDATE note_folders
                SET ignore_in_search = ?, updated_at = ?
                WHERE user_id = ? AND id IN ({placeholders})
                """,
                (flag_val, now, user_id, *target_ids),
            )

        updated = self.get_folder(user_id, folder_id)
        if not updated:
            raise RuntimeError("Falha ao atualizar configuração da pasta.")
        return updated, target_ids

    def get_ignored_folder_ids(self, user_id: int) -> Set[int]:
        """Retorna o conjunto de IDs das pastas marcadas como 'Ignorar na Pesquisa'."""
        return {
            f.id
            for f in self.list_folders(user_id)
            if f.id is not None and f.ignore_in_search
        }

    def delete_folder(self, user_id: int, folder_id: int) -> bool:
        """
        Exclui uma pasta e, em cascata (ON DELETE CASCADE), todas as suas subpastas e notas,
        limpando com segurança apenas as imagens que ficarem sem vínculo em nenhuma outra nota.
        """
        with get_db(self.db_path) as conn:
            cursor = conn.cursor()
            cursor.execute(
                "DELETE FROM note_folders WHERE id = ? AND user_id = ?",
                (folder_id, user_id),
            )
            deleted = cursor.rowcount > 0

        if deleted:
            try:
                ImageService(db_path=self.db_path).cleanup_unlinked_images()
            except Exception as e:
                logger.warning("Aviso ao limpar imagens órfãs após excluir pasta: %s", e)
        return deleted

    def get_folder_path_map(self, user_id: int) -> Dict[int, str]:
        """
        Retorna um dicionário {folder_id: 'Pasta / Subpasta'} para todas as pastas do usuário.
        """
        folders = self.list_folders(user_id)
        return self._build_path_map_from_folders(folders)

    def get_folder_tree_options(
        self,
        user_id: int,
        exclude_folder_id: Optional[int] = None,
    ) -> List[Tuple[Optional[int], str]]:
        """
        Retorna opções hierárquicas de pastas no formato [(None, '📁 Sem pasta (Raiz)'), (id, label), ...].
        Cada opção possui um rótulo garantidamente único que identifica claramente a localização
        hierárquica da pasta, diferenciando pastas com o mesmo nome em diferentes níveis ou ramos.
        """
        folders = self.list_folders(user_id)
        excluded_ids: Set[int] = set()
        if exclude_folder_id is not None:
            excluded_ids.add(exclude_folder_id)
            excluded_ids.update(self._collect_descendant_ids(folders, exclude_folder_id))

        path_map = self._build_path_map_from_folders(folders)

        name_counts: Dict[str, int] = {}
        for f in folders:
            key = f.name_normalized or normalize_text(f.name)
            name_counts[key] = name_counts.get(key, 0) + 1

        children_map: Dict[Optional[int], List[NoteFolder]] = {}
        for f in folders:
            if f.id in excluded_ids:
                continue
            children_map.setdefault(f.parent_id, []).append(f)

        options: List[Tuple[Optional[int], str]] = [(None, "📁 Sem pasta (Raiz)")]
        seen_labels: Set[str] = {options[0][1]}

        def _traverse(parent_id: Optional[int], depth: int):
            for child in children_map.get(parent_id, []):
                norm_key = child.name_normalized or normalize_text(child.name)
                has_homonym = name_counts.get(norm_key, 0) > 1
                full_path = path_map.get(child.id, child.name)

                if depth == 0:
                    label = f"📁 {child.name} (Raiz)" if has_homonym else f"📁 {child.name}"
                else:
                    indent = "   " * depth
                    label = f"{indent}↳ 📂 {full_path}"

                if label in seen_labels:
                    label = f"{label} [#{child.id}]"
                seen_labels.add(label)

                options.append((child.id, label))
                _traverse(child.id, depth + 1)

        _traverse(None, 0)
        return options

    # =========================================================================
    # Gerenciamento de Notas (Independentes de Datas do Diário)
    # =========================================================================

    def get_note(self, user_id: int, note_id: int) -> Optional[NoteItem]:
        """Recupera uma nota específica pelo ID e usuário."""
        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute(
                """
                SELECT n.*, f.name AS folder_name
                FROM notes n
                LEFT JOIN note_folders f ON n.folder_id = f.id
                WHERE n.id = ? AND n.user_id = ?
                """,
                (note_id, user_id),
            )
            row = cursor.fetchone()
            return NoteItem.from_row(row) if row else None
        finally:
            conn.close()

    def list_notes(
        self,
        user_id: int,
        folder_id: Optional[int] = None,
        all_notes: bool = True,
    ) -> List[NoteItem]:
        """
        Lista as notas do usuário.
        Se all_notes=True, retorna todas as notas do usuário (em qualquer pasta ou raiz).
        Se all_notes=False, filtra exatamente por folder_id (incluindo None para raiz).
        """
        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            if all_notes:
                cursor.execute(
                    """
                    SELECT n.*, f.name AS folder_name
                    FROM notes n
                    LEFT JOIN note_folders f ON n.folder_id = f.id
                    WHERE n.user_id = ?
                    ORDER BY n.title_normalized ASC, n.title ASC, n.id ASC
                    """,
                    (user_id,),
                )
            elif folder_id is None:
                cursor.execute(
                    """
                    SELECT n.*, NULL AS folder_name
                    FROM notes n
                    WHERE n.user_id = ? AND n.folder_id IS NULL
                    ORDER BY n.title_normalized ASC, n.title ASC, n.id ASC
                    """,
                    (user_id,),
                )
            else:
                cursor.execute(
                    """
                    SELECT n.*, f.name AS folder_name
                    FROM notes n
                    LEFT JOIN note_folders f ON n.folder_id = f.id
                    WHERE n.user_id = ? AND n.folder_id = ?
                    ORDER BY n.title_normalized ASC, n.title ASC, n.id ASC
                    """,
                    (user_id, folder_id),
                )
            return [NoteItem.from_row(r) for r in cursor.fetchall()]
        finally:
            conn.close()

    def search_notes_by_title(self, user_id: int, title_query: str) -> List[NoteItem]:
        """
        Pesquisa notas do usuário exclusivamente pelo nome (título) da nota salva,
        insensível a maiúsculas/minúsculas e acentuação.
        """
        clean_query = (title_query or "").strip()
        if not clean_query:
            return self.list_notes(user_id, all_notes=True)

        norm_query = normalize_text(clean_query)
        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            cursor.execute(
                """
                SELECT n.*, f.name AS folder_name
                FROM notes n
                LEFT JOIN note_folders f ON n.folder_id = f.id
                WHERE n.user_id = ?
                  AND instr(n.title_normalized, ?) > 0
                ORDER BY n.title_normalized ASC, n.title ASC, n.id ASC
                """,
                (user_id, norm_query),
            )
            return [NoteItem.from_row(r) for r in cursor.fetchall()]
        finally:
            conn.close()

    def get_note_by_title_in_folder(
        self,
        user_id: int,
        title: str,
        folder_id: Optional[int] = None,
    ) -> Optional[NoteItem]:
        """
        Verifica se já existe uma nota com o mesmo título na pasta especificada (ou na raiz).
        """
        clean_title = (title or "").strip()
        if not clean_title:
            return None

        norm_title = normalize_text(clean_title)
        conn = get_connection(self.db_path)
        try:
            cursor = conn.cursor()
            if folder_id is None:
                cursor.execute(
                    """
                    SELECT n.*, NULL AS folder_name
                    FROM notes n
                    WHERE n.user_id = ?
                      AND n.folder_id IS NULL
                      AND n.title_normalized = ?
                    ORDER BY n.id DESC
                    LIMIT 1
                    """,
                    (user_id, norm_title),
                )
            else:
                cursor.execute(
                    """
                    SELECT n.*, f.name AS folder_name
                    FROM notes n
                    LEFT JOIN note_folders f ON n.folder_id = f.id
                    WHERE n.user_id = ?
                      AND n.folder_id = ?
                      AND n.title_normalized = ?
                    ORDER BY n.id DESC
                    LIMIT 1
                    """,
                    (user_id, folder_id, norm_title),
                )
            row = cursor.fetchone()
            return NoteItem.from_row(row) if row else None
        finally:
            conn.close()

    def save_note(
        self,
        user_id: int,
        title: str,
        content: str = "",
        folder_id: Optional[int] = None,
        note_id: Optional[int] = None,
        formatting_json: Optional[str] = None,
    ) -> NoteItem:
        """
        Cria uma nova nota (quando note_id=None) ou atualiza uma nota existente.
        """
        clean_title = (title or "").strip()
        if not clean_title:
            raise ValueError("Informe um nome/título para salvar a nota.")

        norm_title = normalize_text(clean_title)
        norm_content = normalize_text(content)
        now = get_current_timestamp()

        with get_db(self.db_path) as conn:
            cursor = conn.cursor()

            if folder_id is not None:
                cursor.execute(
                    "SELECT id FROM note_folders WHERE id = ? AND user_id = ?",
                    (folder_id, user_id),
                )
                if not cursor.fetchone():
                    raise ValueError("A pasta selecionada não existe.")

            if note_id is None:
                fmt_val = formatting_json if formatting_json is not None else ""
                cursor.execute(
                    """
                    INSERT INTO notes (user_id, folder_id, title, title_normalized, content, content_normalized, formatting_json, created_at, updated_at)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                    """,
                    (user_id, folder_id, clean_title, norm_title, content, norm_content, fmt_val, now, now),
                )
                target_id = cursor.lastrowid
            else:
                cursor.execute(
                    "SELECT id FROM notes WHERE id = ? AND user_id = ?",
                    (note_id, user_id),
                )
                if not cursor.fetchone():
                    raise ValueError("Nota não encontrada para atualização.")

                if formatting_json is None:
                    cursor.execute(
                        """
                        UPDATE notes
                        SET folder_id = ?,
                            title = ?,
                            title_normalized = ?,
                            content = ?,
                            content_normalized = ?,
                            updated_at = ?
                        WHERE id = ? AND user_id = ?
                        """,
                        (folder_id, clean_title, norm_title, content, norm_content, now, note_id, user_id),
                    )
                else:
                    cursor.execute(
                        """
                        UPDATE notes
                        SET folder_id = ?,
                            title = ?,
                            title_normalized = ?,
                            content = ?,
                            content_normalized = ?,
                            formatting_json = ?,
                            updated_at = ?
                        WHERE id = ? AND user_id = ?
                        """,
                        (folder_id, clean_title, norm_title, content, norm_content, formatting_json, now, note_id, user_id),
                    )
                target_id = note_id

        saved = self.get_note(user_id, target_id)
        if not saved:
            raise RuntimeError("Falha ao recuperar a nota após salvamento.")

        # Sincroniza vínculos das imagens referenciadas nesta nota
        try:
            img_svc = ImageService(db_path=self.db_path)
            img_specs = extract_image_specs_from_formatting(saved.formatting_json)
            img_svc.sync_owner_images("note", saved.id, img_specs)
        except Exception as e:
            logger.warning("Aviso ao sincronizar imagens da nota: %s", e)

        return saved

    def move_note(self, user_id: int, note_id: int, target_folder_id: Optional[int]) -> NoteItem:
        """Move uma nota para outra pasta (ou para a raiz se target_folder_id=None)."""
        note = self.get_note(user_id, note_id)
        if not note:
            raise ValueError("Nota não encontrada.")

        return self.save_note(
            user_id=user_id,
            title=note.title,
            content=note.content,
            folder_id=target_folder_id,
            note_id=note.id,
        )

    def delete_note(self, user_id: int, note_id: int) -> bool:
        """Exclui uma nota salva e limpa com segurança imagens sem vínculo restante."""
        with get_db(self.db_path) as conn:
            cursor = conn.cursor()
            cursor.execute(
                "DELETE FROM notes WHERE id = ? AND user_id = ?",
                (note_id, user_id),
            )
            deleted = cursor.rowcount > 0

        if deleted:
            try:
                ImageService(db_path=self.db_path).cleanup_unlinked_images()
            except Exception as e:
                logger.warning("Aviso ao limpar imagens órfãs após excluir nota: %s", e)
        return deleted

    def export_note_to_txt(self, note: NoteItem, target_file_path: str, folder_path: str = "") -> Tuple[bool, str]:
        """Exporta uma nota para arquivo TXT em UTF-8."""
        try:
            os.makedirs(os.path.dirname(os.path.abspath(target_file_path)), exist_ok=True)
            pasta_info = folder_path if folder_path else (note.folder_name or "Raiz")
            header = (
                f"====================================================\n"
                f"NOTA: {note.title}\n"
                f"Pasta: {pasta_info}\n"
                f"Última alteração: {note.updated_at}\n"
                f"====================================================\n\n"
            )
            with open(target_file_path, "w", encoding="utf-8") as f:
                f.write(header)
                f.write(note.content or "")

            return True, f"Nota exportada com sucesso para:\n{target_file_path}"
        except Exception as e:
            return False, f"Erro ao exportar nota: {str(e)}"

