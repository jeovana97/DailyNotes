"""
Motor de Listas Multiníveis (estilo Microsoft Word) para editores CTkTextbox (tk.Text).

Suporta:
- Listas numeradas hierárquicas automáticas (1., 1.1., 1.1.1., 1.2., 2., 2.1., ...)
- Listas com marcadores multiníveis (•, ◦, ▪, ▫)
- Alternância entre lista numerada, lista com marcadores e parágrafo comum preservando níveis
- Tab para avançar nível na hierarquia; Shift+Tab para retornar ao nível anterior
- Enter para continuar a lista no mesmo nível (ou recuar/encerrar ao pressionar Enter em item vazio)
- Shift+Enter para inserir parágrafo/observação entre itens sem quebrar a numeração
- Backspace no início do texto do item para recuar nível ou converter em parágrafo
- Renumeração automática ao inserir, excluir, colar ou reorganizar itens
- Preservação integral de formatações ricas (Negrito, Itálico, Sublinhado, Riscado, Fonte, Tamanho),
  imagens inline, Undo/Redo unificado e cópia/colagem com hierarquia intacta
- Recuo pendente visual (hanging indent) por nível via tags de parágrafo (`rt_list_lvl::N`)
"""

from dataclasses import dataclass
import re
from typing import Callable, Dict, List, Optional, Tuple
import customtkinter as ctk

from utils.editor_history import (
    commit_history_before_action,
    record_history_after_action,
)
from utils.sql_formatter import compute_sql_enter_indent


MAX_LIST_LEVEL = 5  # Suporta até 6 níveis (0..5: 1. até 1.1.1.1.1.1.)
INDENT_SPACES_PER_LEVEL = 3
BULLET_SYMBOLS: Tuple[str, ...] = ("•", "◦", "▪", "▫")

TAG_LIST_LEVEL_PREFIX = "rt_list_lvl::"

# Reconhece:
# - Nível 0: "1. Texto" (ponto obrigatório após o número para não confundir com anos/datas soltas)
# - Subníveis: "1.1 Texto", "1.1. Texto", "1.2.1 Texto", "1.2.1. Texto" (ponto final opcional)
_RE_NUMBERED_LINE = re.compile(r"^([ \t]*)((?:\d+\.)(?:\d+\.?)*)([ \t]+)(.*)$")

# Reconhece marcadores de lista multinível: "• ", "◦ ", "▪ ", "▫ "
_RE_BULLET_LINE = re.compile(r"^([ \t]*)([•◦▪▫])([ \t]+)(.*)$")

# Separador explícito de seção (ex.: "---" ou "===") que reinicia a numeração de uma nova lista
_RE_LIST_RESET_SEPARATOR = re.compile(r"^[ \t]*(?:-{3,}|={3,}|_{3,})[ \t]*$")


@dataclass(frozen=True)
class ParsedListLine:
    """Estrutura de uma linha identificada como item de lista multinível."""

    kind: str           # "numbered" ou "bullet"
    level: int          # 0..MAX_LIST_LEVEL
    prefix: str         # Prefixo completo atual (indent + marcador + separador)
    marker: str         # Marcador puro (ex.: "1.2.1." ou "•")
    body: str           # Conteúdo textual do item (após o prefixo)
    numbers: Tuple[int, ...] = ()


def is_list_separator_line(line: str) -> bool:
    """Retorna True se a linha for um divisor explícito (--- / ===) que inicia nova lista."""
    return bool(_RE_LIST_RESET_SEPARATOR.match(line or ""))


def _indent_to_level(indent: str) -> int:
    expanded = (indent or "").replace("\t", " " * INDENT_SPACES_PER_LEVEL)
    spaces = len(expanded)
    if spaces <= 0:
        return 0
    return min(MAX_LIST_LEVEL, max(1, (spaces + INDENT_SPACES_PER_LEVEL - 1) // INDENT_SPACES_PER_LEVEL))


def parse_list_line(line: str) -> Optional[ParsedListLine]:
    """
    Analisa uma linha de texto e retorna `ParsedListLine` se for um item de lista
    numerada multinível ou lista com marcadores; caso contrário retorna None.
    """
    if not line:
        return None

    m_num = _RE_NUMBERED_LINE.match(line)
    if m_num:
        indent, raw_marker, sep, body = m_num.groups()
        parts_str = [p for p in raw_marker.split(".") if p != ""]
        if not parts_str or len(parts_str) > (MAX_LIST_LEVEL + 1):
            return None
        # Rejeita zeros à esquerda ("01.10") e zero no primeiro nível ("0.5 kg")
        if any((len(p) > 1 and p.startswith("0")) for p in parts_str):
            return None
        try:
            nums = tuple(int(p) for p in parts_str)
        except ValueError:
            return None
        if any(n < 1 or n > 999 for n in nums):
            return None

        level = min(MAX_LIST_LEVEL, len(nums) - 1)
        prefix = f"{indent}{raw_marker}{sep}"
        return ParsedListLine(
            kind="numbered",
            level=level,
            prefix=prefix,
            marker=raw_marker,
            body=body,
            numbers=nums,
        )

    m_bul = _RE_BULLET_LINE.match(line)
    if m_bul:
        indent, symbol, sep, body = m_bul.groups()
        level = _indent_to_level(indent)
        prefix = f"{indent}{symbol}{sep}"
        return ParsedListLine(
            kind="bullet",
            level=level,
            prefix=prefix,
            marker=symbol,
            body=body,
            numbers=(),
        )

    return None


def format_list_prefix(kind: str, level: int, numbers: Optional[Tuple[int, ...]] = None) -> str:
    """
    Formata o prefixo padronizado (indentação + marcador + espaço) para um nível de lista:
    - Numerada:  "1. ", "   1.1. ", "      1.1.1. ", ...
    - Marcador:  "• ",  "   ◦ ",    "      ▪ ",      ...
    """
    clamped = max(0, min(MAX_LIST_LEVEL, int(level)))
    indent = " " * (clamped * INDENT_SPACES_PER_LEVEL)
    if kind == "bullet":
        sym = BULLET_SYMBOLS[clamped % len(BULLET_SYMBOLS)]
        return f"{indent}{sym} "

    nums = list(numbers) if numbers else [1] * (clamped + 1)
    if len(nums) < clamped + 1:
        nums.extend([1] * (clamped + 1 - len(nums)))
    elif len(nums) > clamped + 1:
        nums = nums[: clamped + 1]
    marker = ".".join(str(max(1, int(n))) for n in nums) + "."
    return f"{indent}{marker} "


def compute_renumbered_prefixes(
    lines: List[str],
    level_overrides: Optional[Dict[int, Tuple[str, int]]] = None,
) -> List[Tuple[int, str, str, int, str]]:
    """
    Percorre todas as linhas de um documento (indexadas em 1..N) e calcula a sequência
    correta de prefixos e níveis hierárquicos.

    Retorna lista de tuplas `(line_no, old_prefix, new_prefix, level, kind)` para TODAS
    as linhas de lista presentes no documento.

    Regras de numeração:
    - Parágrafos comuns, observações, linhas em branco e marcadores intercalados NÃO
      zeram os contadores da lista numerada, permitindo inserir textos/observações entre
      itens e continuar a lista normalmente.
    - Separadores explícitos (`---`, `===`, `___`) reiniciam os contadores para uma nova lista.
    """
    overrides = level_overrides or {}
    counters: List[int] = []
    results: List[Tuple[int, str, str, int, str]] = []

    for idx, line in enumerate(lines, start=1):
        parsed = parse_list_line(line)
        override = overrides.get(idx)

        if override is not None:
            kind, target_level = override
            old_prefix = parsed.prefix if parsed is not None else ""
        elif parsed is not None:
            kind = parsed.kind
            target_level = parsed.level
            old_prefix = parsed.prefix
        else:
            if is_list_separator_line(line):
                counters = []
            continue

        clamped_level = max(0, min(MAX_LIST_LEVEL, int(target_level)))

        if kind == "numbered":
            # Ajusta pilha de contadores hierárquicos sem produzir zeros (ex.: 1.0.1 -> 1.1.1)
            if len(counters) > clamped_level + 1:
                counters = counters[: clamped_level + 1]
            while len(counters) < clamped_level:
                counters.append(1)
            if len(counters) == clamped_level:
                counters.append(1)
            else:
                counters[clamped_level] += 1
            new_prefix = format_list_prefix("numbered", clamped_level, tuple(counters))
        else:
            new_prefix = format_list_prefix("bullet", clamped_level)

        results.append((idx, old_prefix, new_prefix, clamped_level, kind))

    return results


class MultilevelListController:
    """
    Controlador interativo de listas multiníveis acoplado ao RichTextController/CTkTextbox.
    """

    def __init__(
        self,
        ctk_textbox: ctk.CTkTextbox,
        rich_text_controller,
        on_change_callback: Optional[Callable[[], None]] = None,
    ):
        self.ctk_textbox = ctk_textbox
        self.tb = ctk_textbox._textbox
        self.rich_text = rich_text_controller
        self.on_change_callback = on_change_callback

        self._configured_level_tags: Dict[int, float] = {}
        self._renumber_job_id: Optional[str] = None
        self._internal_updating = False

        # Referências opcionais aos botões visuais da barra de ferramentas
        self._btn_numbered: Optional[ctk.CTkButton] = None
        self._btn_bullet: Optional[ctk.CTkButton] = None
        self._btn_indent: Optional[ctk.CTkButton] = None
        self._btn_outdent: Optional[ctk.CTkButton] = None

        self._configure_level_tags()
        self._bind_events()

    def attach_toolbar_widgets(
        self,
        btn_numbered: Optional[ctk.CTkButton] = None,
        btn_bullet: Optional[ctk.CTkButton] = None,
        btn_indent: Optional[ctk.CTkButton] = None,
        btn_outdent: Optional[ctk.CTkButton] = None,
    ):
        self._btn_numbered = btn_numbered
        self._btn_bullet = btn_bullet
        self._btn_indent = btn_indent
        self._btn_outdent = btn_outdent

    def _get_scaling(self) -> float:
        try:
            s = float(self.ctk_textbox._get_widget_scaling())
            return s if s > 0 else 1.0
        except Exception:
            return 1.0

    def _configure_level_tags(self):
        """Configura tags de recuo pendente (hanging indent) para cada nível de lista."""
        scaling = round(self._get_scaling(), 3)
        for lvl in range(MAX_LIST_LEVEL + 1):
            if self._configured_level_tags.get(lvl) == scaling:
                continue
            tag = f"{TAG_LIST_LEVEL_PREFIX}{lvl}"
            # Recuo pendente suave alinhando linhas quebradas com o texto após o marcador
            lmargin1 = int(round((lvl * 4) * scaling))
            lmargin2 = int(round((22 + lvl * 28) * scaling))
            try:
                self.tb.tag_configure(tag, lmargin1=lmargin1, lmargin2=lmargin2)
                self._configured_level_tags[lvl] = scaling
            except Exception:
                pass

    def _is_editable(self) -> bool:
        try:
            return str(self.tb.cget("state")) != "disabled"
        except Exception:
            return True

    def _is_assist_popup_open(self) -> bool:
        assist = getattr(self.ctk_textbox, "_editor_assist", None)
        if assist is None:
            return False
        try:
            return bool(assist.is_popup_open)
        except Exception:
            return False

    def _bind_events(self):
        self.tb.bind("<Tab>", self._on_tab_key)
        self.tb.bind("<Shift-Tab>", self._on_shift_tab_key)
        try:
            self.tb.bind("<ISO_Left_Tab>", self._on_shift_tab_key)
        except Exception:
            pass
        self.tb.bind("<Return>", self._on_return_key)
        self.tb.bind("<KP_Enter>", self._on_return_key)
        self.tb.bind("<Shift-Return>", self._on_shift_return_key)
        self.tb.bind("<Shift-KP_Enter>", self._on_shift_return_key)
        self.tb.bind("<BackSpace>", self._on_backspace_key)
        self.tb.bind("<KeyRelease>", self._on_key_release_sync, add="+")
        self.tb.bind("<<Cut>>", self._on_after_cut_or_delete, add="+")

    # =========================================================================
    # Utilitários de linhas e seleção
    # =========================================================================

    def _get_line_text(self, line_no: int) -> str:
        try:
            return self.tb.get(f"{line_no}.0", f"{line_no}.end")
        except Exception:
            return ""

    def _get_total_lines(self) -> int:
        try:
            return int(str(self.tb.index("end-1c")).split(".")[0])
        except Exception:
            return 1

    def _get_selected_line_range(self) -> Tuple[int, int]:
        """Retorna (start_line, end_line) inclusivo da seleção atual ou da linha do cursor."""
        try:
            sel = self.tb.tag_ranges("sel")
            if sel and len(sel) >= 2:
                s_l = int(str(sel[0]).split(".")[0])
                e_l, e_c = map(int, str(sel[1]).split("."))
                # Se a seleção termina exatamente na coluna 0 de uma linha seguinte, não inclui essa linha
                if e_l > s_l and e_c == 0:
                    e_l -= 1
                return s_l, max(s_l, e_l)
        except Exception:
            pass
        cur_line = int(str(self.tb.index("insert")).split(".")[0])
        return cur_line, cur_line

    def _has_selection(self) -> bool:
        try:
            sel = self.tb.tag_ranges("sel")
            return bool(sel and len(sel) >= 2 and self.tb.compare(sel[0], "<", sel[1]))
        except Exception:
            return False

    def _find_previous_list_item(
        self,
        before_line: int,
        preferred_kind: Optional[str] = None,
    ) -> Optional[ParsedListLine]:
        """Localiza o item de lista mais recente acima de `before_line` (respeitando separadores)."""
        for ln in range(before_line - 1, 0, -1):
            text = self._get_line_text(ln)
            if is_list_separator_line(text):
                return None
            parsed = parse_list_line(text)
            if parsed is not None:
                if preferred_kind is None or parsed.kind == preferred_kind:
                    return parsed
        return None

    def _clean_prefix_inline_tags(self, line_no: int, prefix_len: int):
        """Remove sublinhado/riscado acidentais sobre o marcador numérico/bullet, preservando o texto."""
        if prefix_len <= 0:
            return
        start = f"{line_no}.0"
        end = f"{line_no}.{prefix_len}"
        for tag in ("rt_underline", "rt_overstrike"):
            try:
                self.tb.tag_remove(tag, start, end)
            except Exception:
                pass

    def _replace_line_prefix(self, line_no: int, old_len: int, new_prefix: str):
        """
        Substitui exclusivamente o prefixo da linha [line.0, line.old_len), preservando
        100% das tags de formatação rica (negrito/itálico/sublinhado/riscado/fonte) e
        imagens inline no corpo do item.
        """
        if old_len > 0:
            self.tb.delete(f"{line_no}.0", f"{line_no}.{old_len}")
        if new_prefix:
            self.tb.insert(f"{line_no}.0", new_prefix)
            self._clean_prefix_inline_tags(line_no, len(new_prefix))

    def _apply_renumbering_internal(
        self,
        level_overrides: Optional[Dict[int, Tuple[str, int]]] = None,
        preserve_cursor: bool = True,
    ) -> bool:
        """
        Recalcula e aplica prefixos numerados/marcadores e recuos visuais em todo o documento.
        Retorna True se houve alteração de texto em alguma linha.
        """
        self._internal_updating = True
        try:
            cur_line, cur_col = map(int, str(self.tb.index("insert")).split("."))
            raw_text = self.tb.get("1.0", "end-1c")
            lines = raw_text.split("\n")
            plan = compute_renumbered_prefixes(lines, level_overrides=level_overrides)

            text_changed = False
            cursor_delta = 0

            for line_no, old_prefix, new_prefix, _level, _kind in plan:
                if old_prefix != new_prefix:
                    self._replace_line_prefix(line_no, len(old_prefix), new_prefix)
                    text_changed = True
                    if line_no == cur_line:
                        if cur_col >= len(old_prefix):
                            cursor_delta = len(new_prefix) - len(old_prefix)
                        else:
                            cursor_delta = len(new_prefix) - cur_col

            self._apply_visual_indents_from_plan(plan)

            if preserve_cursor:
                new_col = max(0, cur_col + cursor_delta)
                line_end_col = len(self._get_line_text(cur_line))
                new_col = min(new_col, line_end_col)
                self.tb.mark_set("insert", f"{cur_line}.{new_col}")

            return text_changed
        finally:
            self._internal_updating = False

    def _apply_visual_indents_from_plan(
        self,
        plan: List[Tuple[int, str, str, int, str]],
    ):
        """Aplica em lote as tags de recuo pendente `rt_list_lvl::N` conforme o plano atual."""
        self._configure_level_tags()
        for lvl in range(MAX_LIST_LEVEL + 1):
            tag = f"{TAG_LIST_LEVEL_PREFIX}{lvl}"
            try:
                self.tb.tag_remove(tag, "1.0", "end")
            except Exception:
                pass

        batches: Dict[int, List[str]] = {}
        for line_no, _old_p, _new_p, level, _kind in plan:
            batches.setdefault(level, []).extend((f"{line_no}.0", f"{line_no}.end+1c"))

        for level, indices in batches.items():
            if indices:
                try:
                    self.tb.tag_add(f"{TAG_LIST_LEVEL_PREFIX}{level}", *indices)
                except Exception:
                    pass

    def apply_visual_indents(self):
        """Reaplica somente as tags visuais de recuo (ex.: ao abrir/carregar nota salva)."""
        try:
            raw_text = self.tb.get("1.0", "end-1c")
            lines = raw_text.split("\n")
            plan: List[Tuple[int, str, str, int, str]] = []
            for idx, line in enumerate(lines, start=1):
                parsed = parse_list_line(line)
                if parsed is not None:
                    plan.append((idx, parsed.prefix, parsed.prefix, parsed.level, parsed.kind))
            self._apply_visual_indents_from_plan(plan)
        except Exception:
            pass

    def get_cursor_list_state(self) -> Tuple[Optional[str], int]:
        """Retorna `(kind, level)` da linha do cursor (`'numbered'`, `'bullet'` ou `None`)."""
        try:
            cur_line = int(str(self.tb.index("insert")).split(".")[0])
            parsed = parse_list_line(self._get_line_text(cur_line))
            if parsed is not None:
                return parsed.kind, parsed.level
        except Exception:
            pass
        return None, 0

    def _notify_changed(self):
        if self.on_change_callback:
            try:
                self.on_change_callback()
            except Exception:
                pass

    def _finish_list_action(self, refocus: bool = False):
        record_history_after_action(self.ctk_textbox)
        self._notify_changed()
        try:
            self.rich_text.sync_toolbar_state()
        except Exception:
            pass
        if refocus:
            try:
                self.rich_text._refocus_textbox()
            except Exception:
                pass

    # =========================================================================
    # Ações da Barra de Ferramentas (Lista Numerada, Marcadores, Indentar, Recuar)
    # =========================================================================

    def toggle_numbered_list(self):
        """Ativa, converte ou desativa Lista Numerada Multinível nas linhas selecionadas/atual."""
        self._toggle_list_kind("numbered")

    def toggle_bullet_list(self):
        """Ativa, converte ou desativa Lista com Marcadores Multinível nas linhas selecionadas/atual."""
        self._toggle_list_kind("bullet")

    def _toggle_list_kind(self, target_kind: str):
        if not self._is_editable():
            return

        start_l, end_l = self._get_selected_line_range()
        parsed_map: Dict[int, Optional[ParsedListLine]] = {
            ln: parse_list_line(self._get_line_text(ln))
            for ln in range(start_l, end_l + 1)
        }

        # Considera linhas não-vazias (ou a própria linha única se vazia)
        target_lines = [
            ln for ln in range(start_l, end_l + 1)
            if (start_l == end_l) or self._get_line_text(ln).strip() != ""
        ]
        if not target_lines:
            target_lines = [start_l]

        all_already_target = all(
            parsed_map[ln] is not None and parsed_map[ln].kind == target_kind
            for ln in target_lines
        )

        commit_history_before_action(self.ctk_textbox)
        cur_line, cur_col = map(int, str(self.tb.index("insert")).split("."))

        if all_already_target:
            # Desativa a lista nas linhas alvo e renumera o restante
            self._internal_updating = True
            try:
                removed_on_cur = 0
                for ln in target_lines:
                    p = parsed_map[ln]
                    if p is not None:
                        self._replace_line_prefix(ln, len(p.prefix), "")
                        if ln == cur_line:
                            removed_on_cur = len(p.prefix)
                if removed_on_cur > 0:
                    new_col = max(0, cur_col - removed_on_cur)
                    self.tb.mark_set("insert", f"{cur_line}.{new_col}")
            finally:
                self._internal_updating = False
            self._apply_renumbering_internal(preserve_cursor=True)
        else:
            # Ativa ou converte preservando níveis existentes; se linha comum, herda nível da lista anterior
            # (permite continuar uma lista existente após um parágrafo ou observação!)
            prev_same = self._find_previous_list_item(start_l, preferred_kind=target_kind)
            default_level = prev_same.level if prev_same is not None else 0

            overrides: Dict[int, Tuple[str, int]] = {}
            for ln in target_lines:
                p = parsed_map[ln]
                if p is not None:
                    lvl = p.level
                else:
                    # Respeita indentação manual existente se houver (ex.: texto já recuado)
                    raw_line = self._get_line_text(ln)
                    leading_ws = len(raw_line) - len(raw_line.lstrip(" \t"))
                    if leading_ws > 0:
                        lvl = _indent_to_level(raw_line[:leading_ws])
                        # Remove espaços manuais soltos antes de aplicar o prefixo formatado
                        self._internal_updating = True
                        try:
                            self.tb.delete(f"{ln}.0", f"{ln}.{leading_ws}")
                            if ln == cur_line:
                                cur_col = max(0, cur_col - leading_ws)
                                self.tb.mark_set("insert", f"{cur_line}.{cur_col}")
                        finally:
                            self._internal_updating = False
                    else:
                        lvl = default_level
                overrides[ln] = (target_kind, lvl)

            self._apply_renumbering_internal(level_overrides=overrides, preserve_cursor=True)

        self._finish_list_action(refocus=True)

    def indent_list(self, from_keyboard: bool = False) -> bool:
        """
        Avança um nível na hierarquia de lista (`Tab` ou botão Aumentar Nível).
        Retorna True se atuou sobre pelo menos um item de lista; False se texto comum.
        """
        if not self._is_editable():
            return False

        start_l, end_l = self._get_selected_line_range()
        parsed_map: Dict[int, Optional[ParsedListLine]] = {
            ln: parse_list_line(self._get_line_text(ln))
            for ln in range(start_l, end_l + 1)
        }
        list_lines = [ln for ln in range(start_l, end_l + 1) if parsed_map[ln] is not None]

        # Se acionado pelo botão visual em uma linha comum logo abaixo de uma lista, promove para subitem
        if not list_lines:
            if not from_keyboard and start_l == end_l:
                prev_item = self._find_previous_list_item(start_l)
                if prev_item is not None:
                    commit_history_before_action(self.ctk_textbox)
                    target_lvl = min(MAX_LIST_LEVEL, prev_item.level + 1)
                    self._apply_renumbering_internal(
                        level_overrides={start_l: (prev_item.kind, target_lvl)},
                        preserve_cursor=True,
                    )
                    self._finish_list_action(refocus=True)
                    return True
            return False

        # Calcula novo nível respeitando hierarquia coerente (no máximo prev_level + 1 para numeradas)
        overrides: Dict[int, Tuple[str, int]] = {}
        changed_any = False

        # Mantém controle do nível efetivo da linha anterior para lidar com seleções de múltiplos itens
        effective_levels: Dict[int, Tuple[str, int]] = {}
        for ln in range(1, start_l):
            p_prev = parse_list_line(self._get_line_text(ln))
            if p_prev is not None:
                effective_levels[ln] = (p_prev.kind, p_prev.level)
            elif is_list_separator_line(self._get_line_text(ln)):
                effective_levels.clear()

        for ln in range(start_l, end_l + 1):
            p = parsed_map[ln]
            if p is None:
                if is_list_separator_line(self._get_line_text(ln)):
                    effective_levels.clear()
                continue

            if p.kind == "numbered":
                # Busca último item numerado acima
                prev_num_lvl: Optional[int] = None
                for prev_ln in range(ln - 1, 0, -1):
                    if prev_ln in effective_levels and effective_levels[prev_ln][0] == "numbered":
                        prev_num_lvl = effective_levels[prev_ln][1]
                        break
                max_allowed = min(MAX_LIST_LEVEL, (prev_num_lvl + 1) if prev_num_lvl is not None else 0)
            else:
                max_allowed = MAX_LIST_LEVEL

            new_lvl = min(max_allowed, p.level + 1)
            effective_levels[ln] = (p.kind, new_lvl)
            if new_lvl != p.level:
                overrides[ln] = (p.kind, new_lvl)
                changed_any = True

        if not changed_any:
            if not from_keyboard:
                self.rich_text._refocus_textbox()
            return True

        commit_history_before_action(self.ctk_textbox)
        self._apply_renumbering_internal(level_overrides=overrides, preserve_cursor=True)
        self._finish_list_action(refocus=not from_keyboard)
        return True

    def outdent_list(self, from_keyboard: bool = False) -> bool:
        """
        Retorna um nível na hierarquia de lista (`Shift + Tab` ou botão Diminuir Nível).
        Retorna True se atuou sobre pelo menos um item de lista; False se texto comum.
        """
        if not self._is_editable():
            return False

        start_l, end_l = self._get_selected_line_range()
        parsed_map: Dict[int, Optional[ParsedListLine]] = {
            ln: parse_list_line(self._get_line_text(ln))
            for ln in range(start_l, end_l + 1)
        }
        list_lines = [ln for ln in range(start_l, end_l + 1) if parsed_map[ln] is not None]
        if not list_lines:
            return False

        overrides: Dict[int, Tuple[str, int]] = {}
        changed_any = False
        for ln in list_lines:
            p = parsed_map[ln]
            assert p is not None
            new_lvl = max(0, p.level - 1)
            if new_lvl != p.level:
                overrides[ln] = (p.kind, new_lvl)
                changed_any = True

        if not changed_any:
            if not from_keyboard:
                self.rich_text._refocus_textbox()
            return True

        commit_history_before_action(self.ctk_textbox)
        self._apply_renumbering_internal(level_overrides=overrides, preserve_cursor=True)
        self._finish_list_action(refocus=not from_keyboard)
        return True

    # =========================================================================
    # Handlers de Teclado no Editor (Tab, Shift+Tab, Enter, Shift+Enter, Backspace)
    # =========================================================================

    def _on_tab_key(self, _event=None):
        if not self._is_editable() or self._is_assist_popup_open():
            return None
        if self.indent_list(from_keyboard=True):
            return "break"
        return None

    def _on_shift_tab_key(self, _event=None):
        if not self._is_editable() or self._is_assist_popup_open():
            return None
        if self.outdent_list(from_keyboard=True):
            return "break"
        return None

    def _on_shift_return_key(self, _event=None):
        """Shift+Enter dentro de item de lista cria linha de parágrafo/observação sem novo número."""
        if not self._is_editable() or self._is_assist_popup_open():
            return None
        cur_line = int(str(self.tb.index("insert")).split(".")[0])
        if parse_list_line(self._get_line_text(cur_line)) is None:
            return None

        commit_history_before_action(self.ctk_textbox)
        self._internal_updating = True
        try:
            if self._has_selection():
                self.tb.delete("sel.first", "sel.last")
            pos = self.tb.index("insert")
            self.tb.insert(pos, "\n")
            next_line = int(pos.split(".")[0]) + 1
            self.tb.mark_set("insert", f"{next_line}.0")
            self.tb.see(f"{next_line}.0")
        finally:
            self._internal_updating = False

        self._apply_renumbering_internal(preserve_cursor=True)
        self._finish_list_action(refocus=False)
        return "break"

    def _on_return_key(self, event=None):
        """
        Enter dentro de item de lista (comportamento estilo Microsoft Word):
        - Item com texto: cria novo item na linha abaixo no mesmo nível/tipo e renumera.
        - Item vazio em nível > 0: recua um nível (outdent).
        - Item vazio em nível 0: encerra a lista (remove o prefixo e deixa parágrafo livre).
        Fora de listas, delega para a auto-identação SQL exclusivamente quando a tecla é Enter.
        """
        if event is not None:
            keysym = getattr(event, "keysym", "")
            if keysym and keysym not in ("Return", "KP_Enter"):
                return None

        if not self._is_editable() or self._is_assist_popup_open():
            return None

        if self._has_selection():
            # Se a seleção está inteiramente dentro de um item de lista, apaga seleção e continua Enter
            sel_s, sel_e = self._get_selected_line_range()
            if sel_s != sel_e:
                return None

        cur_line, cur_col = map(int, str(self.tb.index("insert")).split("."))
        line_text = self._get_line_text(cur_line)
        parsed = parse_list_line(line_text)
        if parsed is None:
            return self._handle_sql_return_key()

        # Se o cursor estiver ANTES do início do texto (dentro do prefixo), permite comportamento seguro
        prefix_len = len(parsed.prefix)

        commit_history_before_action(self.ctk_textbox)

        # Caso A: item vazio -> recua um nível (se > 0) ou encerra lista (se == 0)
        if parsed.body.strip() == "" and not self._has_selection():
            if parsed.level > 0:
                new_lvl = parsed.level - 1
                self._apply_renumbering_internal(
                    level_overrides={cur_line: (parsed.kind, new_lvl)},
                    preserve_cursor=False,
                )
                updated_p = parse_list_line(self._get_line_text(cur_line))
                end_c = len(updated_p.prefix) if updated_p else 0
                self.tb.mark_set("insert", f"{cur_line}.{end_c}")
                self.tb.see(f"{cur_line}.{end_c}")
            else:
                self._internal_updating = True
                try:
                    self._replace_line_prefix(cur_line, prefix_len, "")
                    self.tb.mark_set("insert", f"{cur_line}.0")
                finally:
                    self._internal_updating = False
                self._apply_renumbering_internal(preserve_cursor=True)
            self._finish_list_action(refocus=False)
            return "break"

        # Caso B: item com conteúdo -> divide a linha e cria novo item no mesmo nível e tipo
        self._internal_updating = True
        try:
            if self._has_selection():
                self.tb.delete("sel.first", "sel.last")
                cur_line, cur_col = map(int, str(self.tb.index("insert")).split("."))

            if cur_col < prefix_len:
                # Cursor dentro do prefixo: insere novo item vazio acima ou move para depois do prefixo
                cur_col = prefix_len
                self.tb.mark_set("insert", f"{cur_line}.{cur_col}")

            # Quebra a linha na posição atual preservando tags da metade direita
            self.tb.insert(f"{cur_line}.{cur_col}", "\n")
            new_line = cur_line + 1

            # Insere prefixo provisório no mesmo nível/tipo (será renumerado imediatamente abaixo)
            provisional_prefix = format_list_prefix(parsed.kind, parsed.level)
            self.tb.insert(f"{new_line}.0", provisional_prefix)
            self._clean_prefix_inline_tags(new_line, len(provisional_prefix))
            self.tb.mark_set("insert", f"{new_line}.{len(provisional_prefix)}")
        finally:
            self._internal_updating = False

        self._apply_renumbering_internal(preserve_cursor=True)
        try:
            self.tb.see("insert")
        except Exception:
            pass
        self._finish_list_action(refocus=False)
        return "break"

    def _detect_line_family_tag(self, line_no: int, col: int) -> Optional[str]:
        """Detecta eventual tag de fonte (`rt_family::*`, ex.: Consolas) ativa na linha SQL."""
        try:
            probe_cols = []
            if col > 0:
                probe_cols.append(col - 1)
            line_txt = self._get_line_text(line_no)
            first_non_space = len(line_txt) - len(line_txt.lstrip(" \t"))
            if first_non_space < len(line_txt):
                probe_cols.append(first_non_space)
            for pc in probe_cols:
                for tag in self.tb.tag_names(f"{line_no}.{pc}"):
                    if tag.startswith("rt_family::"):
                        return tag
        except Exception:
            pass
        return None

    def _handle_sql_return_key(self):
        """
        Mantém e aplica identação SQL automaticamente ao pressionar Enter dentro de um comando SQL:
        - Respeita alinhamento de SELECT (campos após vírgula), FROM, WHERE, JOIN, ON, AND, OR,
          GROUP BY, ORDER BY, HAVING, UPDATE/SET, DELETE, CTEs e subconsultas aninhadas.
        - Se o usuário pressionar Enter em uma linha que contém apenas espaços de identação
          dentro de um bloco SQL, limpa os espaços e retorna à coluna 0.
        - Preserva a fonte monoespaçada (ex.: Consolas) na nova linha e registra no Undo/Redo.
        """
        try:
            has_sel = self._has_selection()
            if has_sel:
                sel_start = str(self.tb.index("sel.first"))
                sel_end = str(self.tb.index("sel.last"))
                s_ln, before_col = map(int, sel_start.split("."))
                e_ln, after_col = map(int, sel_end.split("."))
                if s_ln != e_ln:
                    return None
                cur_line = s_ln
            else:
                cur_line, before_col = map(int, str(self.tb.index("insert")).split("."))
                after_col = before_col

            line_text = self._get_line_text(cur_line)
            cursor_line_before = line_text[:before_col]
            cursor_line_after = line_text[after_col:]
            total_lines = self._get_total_lines()
            next_line = self._get_line_text(cur_line + 1) if cur_line < total_lines else ""

            # Coleta apenas o bloco contíguo acima (O(1) em notas grandes)
            lines_before: List[str] = []
            scan_ln = cur_line - 1
            min_ln = max(1, cur_line - 80)
            while scan_ln >= min_ln:
                ln_txt = self._get_line_text(scan_ln)
                if not ln_txt.strip() or parse_list_line(ln_txt) is not None:
                    break
                lines_before.append(ln_txt)
                scan_ln -= 1
            lines_before.reverse()

            # Caso de saída limpa: 2º Enter em linha contendo somente espaços dentro de bloco SQL
            if not has_sel and line_text != "" and line_text.strip() == "" and lines_before:
                prev_indent = compute_sql_enter_indent(lines_before[:-1], lines_before[-1])
                if prev_indent is not None:
                    commit_history_before_action(self.ctk_textbox)
                    self._internal_updating = True
                    try:
                        try:
                            self.tb.edit_separator()
                        except Exception:
                            pass
                        self.tb.delete(f"{cur_line}.0", f"{cur_line}.end")
                        self.tb.insert(f"{cur_line}.0", "\n")
                        new_cursor = f"{cur_line + 1}.0"
                        self.tb.mark_set("insert", new_cursor)
                        self.tb.see(new_cursor)
                        try:
                            self.tb.edit_separator()
                        except Exception:
                            pass
                    finally:
                        self._internal_updating = False
                    self._finish_list_action(refocus=False)
                    return "break"
                return None

            indent_spaces = compute_sql_enter_indent(
                lines_before,
                cursor_line_before,
                cursor_line_after=cursor_line_after,
                next_line=next_line,
            )
            if indent_spaces is None:
                return None

            inherited_family_tag = self._detect_line_family_tag(cur_line, before_col)
            indent_str = " " * max(0, int(indent_spaces))

            commit_history_before_action(self.ctk_textbox)
            self._internal_updating = True
            try:
                try:
                    self.tb.edit_separator()
                except Exception:
                    pass

                if has_sel:
                    self.tb.delete("sel.first", "sel.last")

                # Ao dividir uma linha no meio, remove espaços extras logo à direita do cursor
                # para alinhar o conteúdo movido exatamente na coluna da nova identação
                leading_after = len(cursor_line_after) - len(cursor_line_after.lstrip(" "))
                if leading_after > 0:
                    self.tb.delete(
                        f"{cur_line}.{before_col}",
                        f"{cur_line}.{before_col + leading_after}",
                    )

                ins_start = f"{cur_line}.{before_col}"
                self.tb.insert(ins_start, "\n" + indent_str)

                new_line = cur_line + 1
                new_col = len(indent_str)
                new_cursor = f"{new_line}.{new_col}"

                # Preserva fonte monoespaçada (ex.: Consolas) nos espaços inseridos
                if inherited_family_tag and self.rich_text is not None:
                    try:
                        self.tb.tag_add(inherited_family_tag, ins_start, new_cursor)
                        self.rich_text._recompute_composite_fonts(ins_start, new_cursor)
                    except Exception:
                        pass

                self.tb.mark_set("insert", new_cursor)
                self.tb.see(new_cursor)

                try:
                    self.tb.edit_separator()
                except Exception:
                    pass
            finally:
                self._internal_updating = False

            self._finish_list_action(refocus=False)
            return "break"
        except Exception:
            return None

    def _on_backspace_key(self, event=None):
        """
        Backspace exatamente logo após o prefixo do item (sem seleção):
        - Nível > 0: diminui um nível (outdent).
        - Nível == 0: remove a numeração/marcador e converte a linha em parágrafo normal.
        Fora de itens de lista (incluindo comandos SQL), retorna None para que o Backspace
        apenas apague normalmente o caractere ou espaço anterior ao cursor.
        """
        if event is not None:
            keysym = getattr(event, "keysym", "")
            if keysym and keysym != "BackSpace":
                return None

        if not self._is_editable() or self._is_assist_popup_open() or self._has_selection():
            return None

        cur_line, cur_col = map(int, str(self.tb.index("insert")).split("."))
        line_text = self._get_line_text(cur_line)
        parsed = parse_list_line(line_text)
        if parsed is None:
            return None

        prefix_len = len(parsed.prefix)
        if cur_col != prefix_len:
            return None

        commit_history_before_action(self.ctk_textbox)
        if parsed.level > 0:
            self._apply_renumbering_internal(
                level_overrides={cur_line: (parsed.kind, parsed.level - 1)},
                preserve_cursor=True,
            )
        else:
            self._internal_updating = True
            try:
                self._replace_line_prefix(cur_line, prefix_len, "")
                self.tb.mark_set("insert", f"{cur_line}.0")
            finally:
                self._internal_updating = False
            self._apply_renumbering_internal(preserve_cursor=True)

        self._finish_list_action(refocus=False)
        return "break"

    def _on_key_release_sync(self, event):
        if self._internal_updating or not self._is_editable():
            return
        keysym = getattr(event, "keysym", "")
        if keysym in ("BackSpace", "Delete"):
            # Quando o usuário exclui linhas/itens via seleção + Delete/Backspace, renumera automaticamente
            self._schedule_renumber_check()
        elif keysym in ("space", "period"):
            # Se o usuário digitou manualmente "1. " no começo da linha, aplica recuo visual imediatamente
            cur_line = int(str(self.tb.index("insert")).split(".")[0])
            if parse_list_line(self._get_line_text(cur_line)) is not None:
                self.apply_visual_indents()
                try:
                    self.rich_text.sync_toolbar_state()
                except Exception:
                    pass

    def _on_after_cut_or_delete(self, _event=None):
        if self._internal_updating or not self._is_editable():
            return
        self._schedule_renumber_check()

    def _schedule_renumber_check(self):
        if self._renumber_job_id is not None:
            try:
                self.tb.after_cancel(self._renumber_job_id)
            except Exception:
                pass
            self._renumber_job_id = None
        try:
            if self.tb.winfo_exists():
                self._renumber_job_id = self.tb.after(15, self._run_deferred_renumber)
        except Exception:
            self._renumber_job_id = None

    def _has_any_list_tag_or_prefix(self) -> bool:
        """Verifica rapidamente se há alguma tag de lista ativa no widget (fast-path O(1))."""
        try:
            for lvl in range(MAX_LIST_LEVEL + 1):
                if self.tb.tag_ranges(f"{TAG_LIST_LEVEL_PREFIX}{lvl}"):
                    return True
        except Exception:
            pass
        return False

    def _run_deferred_renumber(self):
        self._renumber_job_id = None
        if self._internal_updating or not self._is_editable():
            return
        try:
            if not self.tb.winfo_exists():
                return
            if not self._has_any_list_tag_or_prefix():
                return
            changed = self._apply_renumbering_internal(preserve_cursor=True)
            if changed:
                record_history_after_action(self.ctk_textbox)
                self._notify_changed()
            self.rich_text.sync_toolbar_state()
        except Exception:
            pass

    def on_after_paste(self, renumber: bool = True):
        """
        Chamado após colar conteúdo (texto puro ou texto rico + imagens).
        Aplica recuos visuais de listas coladas e mantém a numeração coerente.
        """
        if not self._is_editable():
            return
        try:
            if renumber:
                self._apply_renumbering_internal(preserve_cursor=True)
            else:
                self.apply_visual_indents()
            self.rich_text.sync_toolbar_state()
        except Exception:
            pass
