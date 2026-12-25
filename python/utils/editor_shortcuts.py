"""
Atalhos inteligentes para os editores de texto do DailyNotes (Diário, Notas & Pastas e Leitor/Editor):
- F5: Insere a data e hora atual formatada (DD/MM/AAAA HH:MM) na posição do cursor.
- Ctrl+Space:
    Abre uma lista interativa de sugestões (correções ortográficas do Windows, palavras
    do dicionário personalizado/nota e completamentos de frase) posicionada junto ao cursor,
    sem substituir automaticamente o texto. O usuário navega com ↑/↓ ou mouse e confirma
    com Enter, Tab ou clique (ou cancela com Esc sem alterar a nota).
Todas as operações confirmadas são registradas no EditorHistoryManager (suportando Ctrl+Z / Ctrl+Y)
e preservam a formatação rica (Fonte, Tamanho, Negrito, Itálico, Sublinhado e Riscado).
"""

import datetime
import re
import tkinter as tk
from dataclasses import dataclass
from typing import Callable, List, Optional, Tuple
import customtkinter as ctk

import config
from utils.editor_history import (
    commit_history_before_action,
    record_history_after_action,
)
from utils.text_utils import normalize_text

# Regex para palavras Unicode (inclui acentos, cedilha e hífen interno)
_RE_WORD_CHARS = re.compile(r"[^\W\d_]", re.UNICODE)
_RE_ALL_WORDS = re.compile(r"[^\W\d_]+(?:-[^\W\d_]+)*", re.UNICODE)
_RE_TRAILING_GAP = re.compile(r"^[\s.,;:!?()\"'»”\]\}]{1,4}$")


@dataclass
class SuggestionItem:
    """Representa uma sugestão candidata exibida na lista do Ctrl+Space."""

    replacement: str
    start_offset: int
    end_offset: int
    original: str
    kind: str = "spelling"  # "spelling" | "word" | "phrase"
    move_cursor_to_end: bool = True


def format_current_datetime_br(now: Optional[datetime.datetime] = None) -> str:
    """Retorna data e hora atuais no formato brasileiro 'DD/MM/AAAA HH:MM'."""
    dt = now or datetime.datetime.now()
    return dt.strftime("%d/%m/%Y %H:%M")


def _preserve_case(original: str, suggestion: str) -> str:
    """Adapta a capitalização da sugestão à caixa da palavra original (se aplicável)."""
    if not original or not suggestion:
        return suggestion
    if original.isupper() and len(original) > 1:
        return suggestion.upper()
    if original[0].isupper() and suggestion[0].islower():
        return suggestion[0].upper() + suggestion[1:]
    return suggestion


def _resolve_theme_color(color_token, is_dark: bool) -> str:
    if isinstance(color_token, (tuple, list)):
        return color_token[1 if is_dark else 0]
    return str(color_token)


def insert_current_datetime(
    ctk_textbox: ctk.CTkTextbox,
    on_change_callback: Optional[Callable[[], None]] = None,
    now: Optional[datetime.datetime] = None,
) -> Optional[str]:
    """
    Insere a data e hora atual ('DD/MM/AAAA HH:MM') na posição do cursor (ou substituindo a seleção),
    registrando um passo atômico no histórico de Desfazer/Refazer (Ctrl+Z / Ctrl+Y).
    """
    tb = ctk_textbox._textbox
    try:
        if str(tb.cget("state")) == "disabled":
            return None
    except Exception:
        return None

    stamp = format_current_datetime_br(now)
    commit_history_before_action(ctk_textbox)

    try:
        tb.edit_separator()
    except Exception:
        pass

    if tb.tag_ranges("sel"):
        tb.delete("sel.first", "sel.last")

    start_pos = tb.index("insert")
    tb.insert(start_pos, stamp)
    end_pos = tb.index(f"{start_pos} + {len(stamp)} chars")
    tb.mark_set("insert", end_pos)

    # Aplica estilos de digitação ativos do RichTextController (se houver)
    rich_text = getattr(ctk_textbox, "_rich_text", None)
    if rich_text is not None:
        try:
            from utils.rich_text import TAG_BOLD, TAG_ITALIC, TAG_UNDERLINE, TAG_OVERSTRIKE
            if rich_text.typing_bold:
                tb.tag_add(TAG_BOLD, start_pos, end_pos)
            if rich_text.typing_italic:
                tb.tag_add(TAG_ITALIC, start_pos, end_pos)
            if rich_text.typing_underline:
                tb.tag_add(TAG_UNDERLINE, start_pos, end_pos)
            if rich_text.typing_overstrike:
                tb.tag_add(TAG_OVERSTRIKE, start_pos, end_pos)
            rich_text._recompute_composite_fonts(start_pos, end_pos)
        except Exception:
            pass

    try:
        tb.edit_separator()
    except Exception:
        pass

    record_history_after_action(ctk_textbox)
    try:
        tb.see(end_pos)
        tb.focus_set()
    except Exception:
        pass

    if on_change_callback:
        try:
            on_change_callback()
        except Exception:
            pass

    return stamp


class EditorAssistController:
    """
    Controlador acoplado a um CTkTextbox para:
    - F5: Inserir data e hora atual
    - Ctrl+Space: Exibir lista interativa de sugestões de palavras/correções para o usuário escolher
      (com navegação por setas/mouse, confirmação por Enter/Tab/clique e cancelamento por Esc)
    """

    MAX_SUGGESTIONS = 10
    TARGET_HIGHLIGHT_TAG = "assist_target_highlight"

    def __init__(
        self,
        ctk_textbox: ctk.CTkTextbox,
        spell_service_getter: Callable[[], object],
        on_change_callback: Optional[Callable[[], None]] = None,
        on_after_spell_change: Optional[Callable[[], None]] = None,
        on_status_feedback: Optional[Callable[[str], None]] = None,
    ):
        self.ctk_textbox = ctk_textbox
        self.tb = ctk_textbox._textbox
        self.ctk_textbox._editor_assist = self
        self._get_spell_service = spell_service_getter
        self.on_change_callback = on_change_callback
        self.on_after_spell_change = on_after_spell_change
        self.on_status_feedback = on_status_feedback

        # Estado do popup de sugestões do Ctrl+Space
        self._popup: Optional[tk.Toplevel] = None
        self._popup_listbox: Optional[tk.Listbox] = None
        self._popup_items: List[SuggestionItem] = []
        self._popup_selected_index: int = 0
        self._focus_close_timer_id: Optional[str] = None

        self._bind_events()

    def _bind_events(self):
        self.tb.bind("<F5>", self._on_f5, add="+")
        self.tb.bind("<Control-space>", self._on_ctrl_space)
        self.tb.bind("<Control-Shift-space>", self._on_ctrl_space)
        self.tb.bind("<ButtonPress-1>", lambda _e: self.close_popup(restore_focus=False), add="+")
        self.tb.bind("<Destroy>", lambda _e: self.close_popup(restore_focus=False), add="+")

    @property
    def is_popup_open(self) -> bool:
        try:
            return self._popup is not None and bool(self._popup.winfo_exists())
        except Exception:
            return False

    def _is_editable(self) -> bool:
        try:
            return str(self.tb.cget("state")) != "disabled"
        except Exception:
            return False

    def _on_f5(self, _event=None):
        self.close_popup(restore_focus=False)
        stamp = insert_current_datetime(
            self.ctk_textbox,
            on_change_callback=self.on_change_callback,
        )
        if stamp and self.on_status_feedback:
            try:
                self.on_status_feedback(f"🕒 Data/hora inserida: {stamp}")
            except Exception:
                pass
        return "break"

    def _on_ctrl_space(self, _event=None):
        self.trigger_smart_complete_or_correct()
        return "break"

    # =========================================================================
    # Substituição segura preservando formatação rica e histórico Undo/Redo
    # =========================================================================

    def _replace_span_preserving_tags(
        self,
        start_offset: int,
        end_offset: int,
        replacement: str,
        move_cursor_to_end: bool = True,
    ) -> Tuple[int, int]:
        """Substitui o intervalo [start_offset, end_offset) preservando formatação rica e registrando Undo."""
        start_idx = self.tb.index(f"1.0 + {start_offset} chars")
        end_idx = self.tb.index(f"1.0 + {end_offset} chars")

        # Captura tags de formatação rica da palavra substituída (ignora tags transitórias)
        preserved_tags = [
            t for t in self.tb.tag_names(start_idx)
            if t not in (
                "sel",
                "spelling_error",
                "search_highlight",
                "search_highlight_current",
                self.TARGET_HIGHLIGHT_TAG,
            )
        ]

        orig_cursor_offset = len(self.tb.get("1.0", "insert"))

        commit_history_before_action(self.ctk_textbox)
        try:
            self.tb.edit_separator()
        except Exception:
            pass

        self.tb.delete(start_idx, end_idx)
        self.tb.insert(start_idx, replacement)
        new_end_offset = start_offset + len(replacement)
        new_end_idx = self.tb.index(f"1.0 + {new_end_offset} chars")

        for t in preserved_tags:
            try:
                self.tb.tag_add(t, start_idx, new_end_idx)
            except Exception:
                pass
        self.tb.tag_remove("spelling_error", start_idx, new_end_idx)

        if move_cursor_to_end:
            self.tb.mark_set("insert", new_end_idx)
        else:
            delta = len(replacement) - (end_offset - start_offset)
            adjusted = max(0, orig_cursor_offset + delta)
            self.tb.mark_set("insert", self.tb.index(f"1.0 + {adjusted} chars"))

        try:
            self.tb.edit_separator()
        except Exception:
            pass

        record_history_after_action(self.ctk_textbox)

        try:
            self.tb.see("insert")
            self.tb.focus_set()
        except Exception:
            pass

        if self.on_change_callback:
            try:
                self.on_change_callback()
            except Exception:
                pass
        if self.on_after_spell_change:
            try:
                self.on_after_spell_change()
            except Exception:
                pass

        return start_offset, new_end_offset

    # =========================================================================
    # Coleta de Sugestões (sem substituição automática)
    # =========================================================================

    @staticmethod
    def _find_word_bounds_at(text: str, cursor_offset: int) -> Optional[Tuple[int, int]]:
        """Retorna (start, end) da palavra sob ou imediatamente à esquerda do cursor."""
        n = len(text)
        if n == 0:
            return None

        pos = min(max(0, cursor_offset), n)
        probe = None
        if pos > 0 and _RE_WORD_CHARS.match(text[pos - 1]):
            probe = pos - 1
        elif pos < n and _RE_WORD_CHARS.match(text[pos]):
            probe = pos

        if probe is None:
            return None

        start = probe
        while start > 0 and (
            _RE_WORD_CHARS.match(text[start - 1])
            or (text[start - 1] == "-" and start > 1 and _RE_WORD_CHARS.match(text[start - 2]))
        ):
            start -= 1

        end = probe + 1
        while end < n and (
            _RE_WORD_CHARS.match(text[end])
            or (text[end] == "-" and end + 1 < n and _RE_WORD_CHARS.match(text[end + 1]))
        ):
            end += 1

        return (start, end)

    @staticmethod
    def _find_adjacent_previous_word_on_line(
        text: str, cursor_offset: int
    ) -> Optional[Tuple[int, int]]:
        """
        Quando o cursor está imediatamente após espaço ou pontuação curta na mesma linha
        (ex.: 'revisar relatorio. |'), retorna o span da última palavra logo antes desse gap.
        Nunca salta para outras linhas ou palavras distantes.
        """
        line_start = text.rfind("\n", 0, cursor_offset) + 1
        before = text[line_start:cursor_offset]
        if not before:
            return None

        last_match = None
        for m in _RE_ALL_WORDS.finditer(before):
            last_match = m
        if last_match is None:
            return None

        gap = before[last_match.end():]
        if not gap or not _RE_TRAILING_GAP.match(gap):
            return None

        return (line_start + last_match.start(), line_start + last_match.end())

    @staticmethod
    def _find_phrase_completion(full_text: str, cursor_offset: int) -> Optional[Tuple[int, int, List[str]]]:
        """
        Procura no texto anterior da própria nota uma frase que comece exatamente pelo
        fragmento atual da linha antes do cursor (mínimo 2 palavras e >= 4 chars),
        retornando (replace_start, replace_end, [frases_completas]).
        """
        line_start = full_text.rfind("\n", 0, cursor_offset) + 1
        fragment = full_text[line_start:cursor_offset]
        stripped_frag = fragment.lstrip()
        if len(stripped_frag) < 4 or " " not in stripped_frag:
            return None

        frag_start = cursor_offset - len(stripped_frag)
        norm_frag = normalize_text(stripped_frag)
        if not norm_frag or len(norm_frag) < 4:
            return None

        search_area = full_text[:frag_start]
        if not search_area.strip():
            return None

        candidates: List[str] = []
        seen = set()
        for line in search_area.splitlines():
            clean_line = line.strip()
            if len(clean_line) <= len(stripped_frag):
                continue
            norm_line = normalize_text(clean_line)
            idx = norm_line.find(norm_frag)
            if idx != -1:
                if idx > 0 and _RE_WORD_CHARS.match(norm_line[idx - 1]):
                    continue
                completion = clean_line[idx:].strip()
                if len(completion) > len(stripped_frag) and completion.lower() not in seen:
                    seen.add(completion.lower())
                    candidates.append(completion)
                    if len(candidates) >= 4:
                        break

        if candidates:
            return (frag_start, cursor_offset, candidates)
        return None

    @staticmethod
    def _collect_prefix_matches_from_vocab(
        prefix: str,
        full_text: str,
        exclude_span: Tuple[int, int],
        custom_words: Optional[List[str]] = None,
    ) -> List[str]:
        """Retorna palavras do dicionário personalizado e do próprio texto que completam `prefix`."""
        norm_prefix = normalize_text(prefix)
        if len(norm_prefix) < 2:
            return []

        results: List[str] = []
        seen = {norm_prefix}

        # 1. Dicionário personalizado
        for w in (custom_words or []):
            nw = normalize_text(w)
            if len(nw) > len(norm_prefix) and nw.startswith(norm_prefix) and nw not in seen:
                seen.add(nw)
                results.append(w)

        # 2. Palavras já usadas no texto atual (fora do trecho que está sendo digitado)
        ex_s, ex_e = exclude_span
        for m in _RE_ALL_WORDS.finditer(full_text):
            if m.start() == ex_s and m.end() == ex_e:
                continue
            w = m.group(0)
            nw = normalize_text(w)
            if len(nw) > len(norm_prefix) and nw.startswith(norm_prefix) and nw not in seen:
                seen.add(nw)
                results.append(w)
                if len(results) >= 8:
                    break

        return results

    def _is_in_syntax_block(self, char_offset: int) -> bool:
        try:
            idx = self.tb.index(f"1.0 + {char_offset} chars")
            return any(t.startswith("syntax_") for t in self.tb.tag_names(idx))
        except Exception:
            return False

    def collect_suggestions(self) -> List[SuggestionItem]:
        """
        Coleta a lista ordenada de possíveis substituições para a palavra/trecho no cursor
        (ou erro ortográfico imediatamente adjacente na mesma linha), sem alterar o texto.
        """
        if not self._is_editable():
            return []

        full_text = self.tb.get("1.0", "end-1c")
        if not full_text.strip():
            return []

        cursor_offset = len(self.tb.get("1.0", "insert"))
        spell_service = self._get_spell_service() if self._get_spell_service else None
        spell_ok = bool(spell_service and getattr(spell_service, "is_available", False))
        custom_words = list(getattr(spell_service, "_custom_words", ())) if spell_service else []

        items: List[SuggestionItem] = []
        seen_keys = set()

        def _append_item(item: SuggestionItem):
            if len(items) >= self.MAX_SUGGESTIONS:
                return
            if not item.replacement or item.replacement.lower() == item.original.lower():
                return
            key = (item.start_offset, item.end_offset, item.replacement.lower())
            if key in seen_keys:
                return
            seen_keys.add(key)
            items.append(item)

        phrase_match = self._find_phrase_completion(full_text, cursor_offset)
        word_bounds = self._find_word_bounds_at(full_text, cursor_offset)

        if word_bounds is not None:
            w_start, w_end = word_bounds
            word = full_text[w_start:w_end]
            norm_word = normalize_text(word)

            is_word_error = False
            if spell_ok and not self._is_in_syntax_block(w_start):
                is_word_error = bool(spell_service.check_text(word))

            if is_word_error:
                # 1. Sugestões do corretor ortográfico do Windows
                win_sugs = spell_service.get_suggestions(word, limit=self.MAX_SUGGESTIONS) if spell_ok else []
                for sug in win_sugs:
                    _append_item(
                        SuggestionItem(
                            replacement=_preserve_case(word, sug),
                            start_offset=w_start,
                            end_offset=w_end,
                            original=word,
                            kind="spelling",
                            move_cursor_to_end=True,
                        )
                    )

                # 2. Palavras do dicionário personalizado / nota que completam o prefixo
                vocab_sugs = self._collect_prefix_matches_from_vocab(
                    word, full_text, (w_start, w_end), custom_words
                )
                for sug in vocab_sugs:
                    _append_item(
                        SuggestionItem(
                            replacement=_preserve_case(word, sug),
                            start_offset=w_start,
                            end_offset=w_end,
                            original=word,
                            kind="word",
                            move_cursor_to_end=True,
                        )
                    )
            else:
                # Palavra ortograficamente válida: oferece apenas extensões/completamentos reais
                vocab_sugs = self._collect_prefix_matches_from_vocab(
                    word, full_text, (w_start, w_end), custom_words
                )
                for sug in vocab_sugs:
                    _append_item(
                        SuggestionItem(
                            replacement=_preserve_case(word, sug),
                            start_offset=w_start,
                            end_offset=w_end,
                            original=word,
                            kind="word",
                            move_cursor_to_end=True,
                        )
                    )

                if spell_ok and len(norm_word) >= 3 and not self._is_in_syntax_block(w_start):
                    win_sugs = spell_service.get_suggestions(word, limit=self.MAX_SUGGESTIONS)
                    for sug in win_sugs:
                        ns = normalize_text(sug)
                        if len(ns) > len(norm_word) and ns.startswith(norm_word):
                            _append_item(
                                SuggestionItem(
                                    replacement=_preserve_case(word, sug),
                                    start_offset=w_start,
                                    end_offset=w_end,
                                    original=word,
                                    kind="word",
                                    move_cursor_to_end=True,
                                )
                            )

            # Completamentos de frase anteriores na nota (se houver)
            if phrase_match is not None:
                p_start, p_end, p_cands = phrase_match
                p_orig = full_text[p_start:p_end]
                for cand in p_cands:
                    _append_item(
                        SuggestionItem(
                            replacement=cand,
                            start_offset=p_start,
                            end_offset=p_end,
                            original=p_orig,
                            kind="phrase",
                            move_cursor_to_end=True,
                        )
                    )
            return items

        # Cursor após espaço/pontuação curta na mesma linha: verifica erro imediatamente anterior
        if spell_ok:
            adj_bounds = self._find_adjacent_previous_word_on_line(full_text, cursor_offset)
            if adj_bounds is not None:
                a_start, a_end = adj_bounds
                if not self._is_in_syntax_block(a_start):
                    adj_word = full_text[a_start:a_end]
                    if spell_service.check_text(adj_word):
                        win_sugs = spell_service.get_suggestions(adj_word, limit=self.MAX_SUGGESTIONS)
                        for sug in win_sugs:
                            _append_item(
                                SuggestionItem(
                                    replacement=_preserve_case(adj_word, sug),
                                    start_offset=a_start,
                                    end_offset=a_end,
                                    original=adj_word,
                                    kind="spelling",
                                    move_cursor_to_end=False,
                                )
                            )

        # Frase anterior completável mesmo após espaço
        if phrase_match is not None:
            p_start, p_end, p_cands = phrase_match
            p_orig = full_text[p_start:p_end]
            for cand in p_cands:
                _append_item(
                    SuggestionItem(
                        replacement=cand,
                        start_offset=p_start,
                        end_offset=p_end,
                        original=p_orig,
                        kind="phrase",
                        move_cursor_to_end=True,
                    )
                )

        return items

    # =========================================================================
    # Popup Interativo de Sugestões (Ctrl + Space)
    # =========================================================================

    def trigger_smart_complete_or_correct(self) -> Optional[List[str]]:
        """
        Acionado por Ctrl+Space:
        - Coleta as possíveis palavras/trechos de substituição sem alterar o texto.
        - Apresenta a lista interativa junto ao cursor para o usuário selecionar ou
          pressionar Enter para confirmar.
        Retorna a lista de sugestões apresentadas, ou None se não houver sugestões.
        """
        if not self._is_editable():
            return None

        # Se o popup já está aberto, Ctrl+Space novamente avança para a próxima opção
        if self.is_popup_open and self._popup_items:
            self.select_next_option()
            return self.get_popup_options()

        items = self.collect_suggestions()
        if not items:
            self.close_popup(restore_focus=True)
            if self.on_status_feedback:
                try:
                    self.on_status_feedback("ℹ️ Nenhuma sugestão disponível para esta palavra.")
                except Exception:
                    pass
            return None

        self._open_suggestion_popup(items)
        return self.get_popup_options()

    def get_popup_options(self) -> List[str]:
        """Retorna os textos das sugestões atualmente exibidas no popup."""
        return [item.replacement for item in self._popup_items]

    def get_selected_index(self) -> int:
        """Retorna o índice da sugestão atualmente selecionada no popup."""
        if not self._popup_items:
            return -1
        return self._popup_selected_index

    def select_option(self, index: int) -> int:
        """Seleciona uma opção específica na lista de sugestões (sem aplicar ainda)."""
        if not self._popup_items:
            return -1
        idx = index % len(self._popup_items)
        self._popup_selected_index = idx
        if self._popup_listbox is not None:
            try:
                if self._popup_listbox.winfo_exists():
                    self._popup_listbox.selection_clear(0, "end")
                    self._popup_listbox.selection_set(idx)
                    self._popup_listbox.activate(idx)
                    self._popup_listbox.see(idx)
            except Exception:
                pass
        self._highlight_target_item(self._popup_items[idx])
        return idx

    def select_next_option(self) -> int:
        """Move a seleção do popup para a próxima sugestão (com retorno cíclico)."""
        if not self._popup_items:
            return -1
        return self.select_option(self._popup_selected_index + 1)

    def select_prev_option(self) -> int:
        """Move a seleção do popup para a sugestão anterior (com retorno cíclico)."""
        if not self._popup_items:
            return -1
        return self.select_option(self._popup_selected_index - 1)

    def confirm_selection(self, index: Optional[int] = None) -> Optional[Tuple[str, str]]:
        """
        Confirma a substituição da opção selecionada (Enter, Tab ou clique),
        fecha o popup e aplica o texto preservando formatação e Undo/Redo.
        """
        if not self._popup_items:
            self.close_popup(restore_focus=True)
            return None

        if index is None:
            idx = self._popup_selected_index
            if self._popup_listbox is not None:
                try:
                    sel = self._popup_listbox.curselection()
                    if sel:
                        idx = int(sel[0])
                except Exception:
                    pass
        else:
            idx = index

        if idx < 0 or idx >= len(self._popup_items):
            self.close_popup(restore_focus=True)
            return None

        chosen = self._popup_items[idx]
        self.close_popup(restore_focus=False)

        self._replace_span_preserving_tags(
            chosen.start_offset,
            chosen.end_offset,
            chosen.replacement,
            move_cursor_to_end=chosen.move_cursor_to_end,
        )

        if self.on_status_feedback:
            try:
                action_lbl = "Corrigido" if chosen.kind == "spelling" else "Substituído"
                self.on_status_feedback(f"✨ {action_lbl}: {chosen.original} → {chosen.replacement}")
            except Exception:
                pass

        return (chosen.original, chosen.replacement)

    def close_popup(self, restore_focus: bool = True):
        """Fecha a lista de sugestões sem alterar a nota e remove destaque temporário."""
        self._cancel_focus_close_timer()
        self._clear_target_highlight()
        self._popup_items = []
        self._popup_selected_index = 0
        self._popup_listbox = None

        if self._popup is not None:
            try:
                if self._popup.winfo_exists():
                    self._popup.destroy()
            except Exception:
                pass
            self._popup = None

        if restore_focus:
            try:
                if self.tb.winfo_exists():
                    self.tb.focus_set()
            except Exception:
                pass

    def _cancel_focus_close_timer(self):
        if self._focus_close_timer_id is not None:
            try:
                self.tb.after_cancel(self._focus_close_timer_id)
            except Exception:
                pass
            self._focus_close_timer_id = None

    def _clear_target_highlight(self):
        try:
            if self.tb.winfo_exists():
                self.tb.tag_remove(self.TARGET_HIGHLIGHT_TAG, "1.0", "end")
        except Exception:
            pass

    def _highlight_target_item(self, item: SuggestionItem):
        """Destaca discretamente no editor o trecho exato que será substituído."""
        try:
            if not self.tb.winfo_exists():
                return
            is_dark = (ctk.get_appearance_mode() == "Dark")
            bg_col = "#1E3A5F" if is_dark else "#DBEAFE"
            self.tb.tag_configure(self.TARGET_HIGHLIGHT_TAG, background=bg_col, underline=True)
            self.tb.tag_remove(self.TARGET_HIGHLIGHT_TAG, "1.0", "end")
            s_idx = self.tb.index(f"1.0 + {item.start_offset} chars")
            e_idx = self.tb.index(f"1.0 + {item.end_offset} chars")
            self.tb.tag_add(self.TARGET_HIGHLIGHT_TAG, s_idx, e_idx)
            self.tb.see(s_idx)
        except Exception:
            pass

    def _compute_popup_position(self, anchor_offset: int, popup_w: int, popup_h: int) -> Tuple[int, int]:
        """Calcula coordenadas (x, y) de tela para exibir o popup próximo ao cursor/alvo."""
        try:
            anchor_idx = self.tb.index(f"1.0 + {anchor_offset} chars")
            self.tb.see(anchor_idx)
            bbox = self.tb.bbox(anchor_idx)
            if not bbox:
                bbox = self.tb.bbox("insert")
            if bbox:
                bx, by, _bw, bh = bbox
                x = self.tb.winfo_rootx() + bx
                y = self.tb.winfo_rooty() + by + bh + 4
                above_y = self.tb.winfo_rooty() + by - popup_h - 4
            else:
                x = self.tb.winfo_rootx() + 24
                y = self.tb.winfo_rooty() + 28
                above_y = y

            screen_w = self.tb.winfo_screenwidth()
            screen_h = self.tb.winfo_screenheight()

            if x + popup_w > screen_w - 16:
                x = max(16, screen_w - popup_w - 16)
            if y + popup_h > screen_h - 40 and above_y >= 16:
                y = above_y
            return max(8, x), max(8, y)
        except Exception:
            return 100, 100

    def _open_suggestion_popup(self, items: List[SuggestionItem]):
        """Cria e exibe a janela flutuante com a lista de sugestões do Ctrl+Space."""
        self.close_popup(restore_focus=False)
        self._popup_items = list(items)
        self._popup_selected_index = 0

        is_dark = (ctk.get_appearance_mode() == "Dark")
        bg_card = _resolve_theme_color(config.COLORS["card_dark"], is_dark)
        bg_header = _resolve_theme_color(config.COLORS["card_dark_alt"], is_dark)
        fg_text = _resolve_theme_color(config.COLORS["text_dark"], is_dark)
        fg_muted = _resolve_theme_color(config.COLORS["text_muted"], is_dark)
        border_col = _resolve_theme_color(config.COLORS["primary"], is_dark)
        sel_bg = _resolve_theme_color(config.COLORS["primary"], is_dark)

        top_parent = self.tb.winfo_toplevel()
        popup = tk.Toplevel(top_parent)
        popup.wm_overrideredirect(True)
        try:
            popup.wm_attributes("-topmost", True)
        except Exception:
            pass
        popup.configure(bg=border_col)

        container = tk.Frame(popup, bg=bg_card, bd=0)
        container.pack(fill="both", expand=True, padx=1, pady=1)

        # Cabeçalho discreto mostrando a palavra-alvo e atalhos
        first_orig = items[0].original
        short_orig = first_orig if len(first_orig) <= 22 else first_orig[:19] + "..."
        header = tk.Frame(container, bg=bg_header)
        header.pack(fill="x")
        lbl_hdr = tk.Label(
            header,
            text=f"✨ Sugestões para '{short_orig}'  •  ↑↓  Enter  Esc",
            bg=bg_header,
            fg=fg_muted,
            font=("Segoe UI", 8, "bold"),
            anchor="w",
            padx=8,
            pady=4,
        )
        lbl_hdr.pack(fill="x")

        # Lista de opções
        list_frame = tk.Frame(container, bg=bg_card)
        list_frame.pack(fill="both", expand=True, padx=2, pady=2)

        visible_rows = min(len(items), 8)
        max_text_len = max(len(it.replacement) for it in items)
        est_width = max(240, min(460, max_text_len * 9 + 46))
        est_height = 26 + visible_rows * 26 + 10

        listbox = tk.Listbox(
            list_frame,
            height=visible_rows,
            activestyle="none",
            exportselection=False,
            bg=bg_card,
            fg=fg_text,
            selectbackground=sel_bg,
            selectforeground="#FFFFFF",
            highlightthickness=0,
            bd=0,
            relief="flat",
            font=("Segoe UI", 11),
            cursor="hand2",
        )
        listbox.pack(side="left", fill="both", expand=True)

        if len(items) > visible_rows:
            scrollbar = tk.Scrollbar(list_frame, orient="vertical", command=listbox.yview)
            scrollbar.pack(side="right", fill="y")
            listbox.configure(yscrollcommand=scrollbar.set)

        for item in items:
            prefix = "  " if item.kind != "phrase" else "  ↳ "
            listbox.insert("end", f"{prefix}{item.replacement}")

        self._popup = popup
        self._popup_listbox = listbox

        # Posiciona próximo ao início da palavra/trecho alvo
        px, py = self._compute_popup_position(items[0].start_offset, est_width, est_height)
        popup.geometry(f"{est_width}x{est_height}+{px}+{py}")

        # Seleciona a primeira sugestão e destaca o alvo no texto
        self.select_option(0)

        # Bindings de teclado e mouse no popup
        listbox.bind("<Down>", lambda _e: (self.select_next_option(), "break")[1])
        listbox.bind("<Up>", lambda _e: (self.select_prev_option(), "break")[1])
        listbox.bind("<Home>", lambda _e: (self.select_option(0), "break")[1])
        listbox.bind("<End>", lambda _e: (self.select_option(len(self._popup_items) - 1), "break")[1])
        listbox.bind("<Return>", lambda _e: (self.confirm_selection(), "break")[1])
        listbox.bind("<KP_Enter>", lambda _e: (self.confirm_selection(), "break")[1])
        listbox.bind("<Tab>", lambda _e: (self.confirm_selection(), "break")[1])
        listbox.bind("<Escape>", lambda _e: (self.close_popup(restore_focus=True), "break")[1])
        listbox.bind("<Control-space>", lambda _e: (self.select_next_option(), "break")[1])
        listbox.bind("<Control-Shift-space>", lambda _e: (self.select_prev_option(), "break")[1])

        def _on_mouse_motion(event):
            try:
                idx = listbox.nearest(event.y)
                if 0 <= idx < len(self._popup_items) and idx != self._popup_selected_index:
                    self.select_option(idx)
            except Exception:
                pass

        def _on_mouse_click(event):
            try:
                idx = listbox.nearest(event.y)
                if 0 <= idx < len(self._popup_items):
                    self.confirm_selection(index=idx)
            except Exception:
                pass
            return "break"

        listbox.bind("<Motion>", _on_mouse_motion)
        listbox.bind("<ButtonRelease-1>", _on_mouse_click)
        popup.bind("<Escape>", lambda _e: (self.close_popup(restore_focus=True), "break")[1])
        popup.bind("<FocusOut>", self._on_popup_focus_out)
        listbox.bind("<FocusOut>", self._on_popup_focus_out)

        try:
            popup.lift()
            listbox.focus_set()
        except Exception:
            pass

    def _on_popup_focus_out(self, _event=None):
        """Fecha o popup se o foco sair completamente dele (ex.: clique fora)."""
        self._cancel_focus_close_timer()
        try:
            if self.tb.winfo_exists():
                self._focus_close_timer_id = self.tb.after(60, self._check_focus_and_close)
        except Exception:
            pass

    def _check_focus_and_close(self):
        self._focus_close_timer_id = None
        if not self.is_popup_open:
            return
        try:
            focused = self._popup.focus_get()
            if focused is not None and (
                focused is self._popup
                or focused is self._popup_listbox
                or str(focused).startswith(str(self._popup))
            ):
                return
        except Exception:
            pass
        self.close_popup(restore_focus=False)
