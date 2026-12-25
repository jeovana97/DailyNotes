"""
Barra de pesquisa rápida dentro da nota (Ctrl + F).

Fornece busca incremental de palavras ou trechos de texto dentro do conteúdo da nota
atualmente aberta (Diário do Dia, Notas & Pastas e Leitor de Anotação), sem interferir
na Pesquisa Avançada global do aplicativo.
"""

from typing import Optional, Callable, List, Tuple
import customtkinter as ctk

import config
from views.components.responsive_toolbar import WidgetTooltip
from utils.syntax_highlighter import (
    highlight_search_matches,
    focus_search_match,
    clear_search_highlights,
)


class InNoteFindBar(ctk.CTkFrame):
    """
    Barra compacta de busca local (Ctrl + F) acoplável a qualquer CTkTextbox.
    - Pesquisa palavras ou trechos literais (insensível a maiúsculas e acentuação)
    - Destaca todas as ocorrências no texto e realça a ocorrência ativa
    - Navegação por botões (▲ / ▼) e teclado (Enter / Shift+Enter / F3 / Shift+F3)
    - Exibe a contagem de resultados ('1 de 5' ou '0 resultados')
    - Fecha com Esc ou botão ✕, limpando destaques e retornando foco ao editor
    """

    LARGE_TEXT_THRESHOLD = 25000
    DEBOUNCE_LARGE_MS = 75

    def __init__(
        self,
        master,
        textbox: ctk.CTkTextbox,
        pack_before_widget=None,
        padx: int = 12,
        on_close: Optional[Callable[[], None]] = None,
    ):
        super().__init__(
            master,
            height=40,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.textbox = textbox
        self._pack_before = pack_before_widget if pack_before_widget is not None else textbox
        self._padx = padx
        self._on_close = on_close

        self.is_open: bool = False
        self.matches: List[Tuple[str, str]] = []
        self.current_index: int = -1
        self._last_query: str = ""
        self._debounce_timer_id: Optional[str] = None
        self._tooltips: List[WidgetTooltip] = []

        self._build_ui()
        self._bind_internal_shortcuts()

    def _build_ui(self):
        inner = ctk.CTkFrame(self, fg_color="transparent")
        inner.pack(fill="x", expand=True, padx=8, pady=4)

        self.lbl_icon = ctk.CTkLabel(
            inner,
            text="🔍",
            font=ctk.CTkFont(size=13),
            text_color=config.COLORS["text_muted"],
            width=22,
        )
        self.lbl_icon.pack(side="left", padx=(2, 4))

        self.entry_query = ctk.CTkEntry(
            inner,
            height=28,
            width=260,
            corner_radius=6,
            placeholder_text="Localizar na nota...",
            font=ctk.CTkFont(size=12),
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
            text_color=config.COLORS["text_dark"],
        )
        self.entry_query.pack(side="left", fill="x", expand=True, padx=(0, 8))

        self.lbl_count = ctk.CTkLabel(
            inner,
            text="",
            width=92,
            anchor="e",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_muted"],
        )
        self.lbl_count.pack(side="left", padx=(0, 6))

        self.btn_prev = ctk.CTkButton(
            inner,
            text="▲",
            width=30,
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["card_dark"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self.prev_match,
        )
        self.btn_prev.pack(side="left", padx=(0, 3))

        self.btn_next = ctk.CTkButton(
            inner,
            text="▼",
            width=30,
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["card_dark"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self.next_match,
        )
        self.btn_next.pack(side="left", padx=(0, 6))

        self.btn_close = ctk.CTkButton(
            inner,
            text="✕",
            width=28,
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color="transparent",
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["text_muted"],
            command=self.close,
        )
        self.btn_close.pack(side="left")

        self._tooltips.extend([
            WidgetTooltip(self.btn_prev, "Ocorrência anterior (Shift+Enter / Shift+F3)"),
            WidgetTooltip(self.btn_next, "Próxima ocorrência (Enter / F3)"),
            WidgetTooltip(self.btn_close, "Fechar pesquisa (Esc)"),
        ])
        self._update_nav_buttons_state()

    def _bind_internal_shortcuts(self):
        raw_entry = self.entry_query._entry
        raw_entry.bind("<KeyRelease>", self._on_entry_key_release, add="+")
        raw_entry.bind("<<Paste>>", lambda _e: self.after(1, self._on_entry_text_changed), add="+")
        raw_entry.bind("<<Cut>>", lambda _e: self.after(1, self._on_entry_text_changed), add="+")

        for seq in ("<Return>", "<KP_Enter>"):
            raw_entry.bind(seq, self._on_enter_pressed)
        for seq in ("<Shift-Return>", "<Shift-KP_Enter>"):
            raw_entry.bind(seq, self._on_shift_enter_pressed)

        raw_entry.bind("<F3>", lambda _e: (self.next_match(), "break")[1])
        raw_entry.bind("<Shift-F3>", lambda _e: (self.prev_match(), "break")[1])
        raw_entry.bind("<Escape>", lambda _e: (self.close(), "break")[1])
        raw_entry.bind("<Control-f>", self._on_ctrl_f_inside_entry)
        raw_entry.bind("<Control-F>", self._on_ctrl_f_inside_entry)

    # =========================================================================
    # Propriedades e API Pública
    # =========================================================================

    @property
    def query(self) -> str:
        """Retorna o texto atualmente digitado no campo de pesquisa."""
        try:
            return self.entry_query.get()
        except Exception:
            return ""

    def _get_selected_editor_text(self) -> str:
        """Retorna a seleção de linha única do editor para pré-preencher o Ctrl+F."""
        try:
            tb = self.textbox._textbox
            sel = tb.tag_ranges("sel")
            if not sel:
                return ""
            selected = tb.get(sel[0], sel[1])
            if not selected or "\n" in selected or len(selected) > 120:
                return ""
            return selected
        except Exception:
            return ""

    def open(self, initial_query: Optional[str] = None):
        """Abre (ou foca) a barra de pesquisa na nota atual."""
        was_open = self.is_open
        if not self.is_open:
            self.is_open = True
            try:
                if self._pack_before is not None and self._pack_before.winfo_exists():
                    self.pack(
                        before=self._pack_before,
                        fill="x",
                        padx=self._padx,
                        pady=(6, 2),
                    )
                else:
                    self.pack(fill="x", padx=self._padx, pady=(6, 2))
            except Exception:
                self.pack(fill="x", padx=self._padx, pady=(6, 2))

        prefill = initial_query
        if prefill is None:
            # Se o usuário selecionou um trecho no editor antes de apertar Ctrl+F, usa a seleção
            sel_text = self._get_selected_editor_text()
            if sel_text:
                prefill = sel_text

        if prefill is not None:
            self.set_query(prefill, run_search=True)
        elif not was_open and self.query:
            # Reabriu mantendo o último termo pesquisado: re-destaca no texto atual
            self.find(self.query, keep_position=False)
        else:
            self._update_count_ui()

        self._focus_and_select_query()

    def close(self, restore_focus: bool = True):
        """Fecha a barra de pesquisa, remove destaques e retorna o foco à nota."""
        self._cancel_debounce()
        was_open = self.is_open
        self.is_open = False
        self.matches = []
        self.current_index = -1

        try:
            self.pack_forget()
        except Exception:
            pass

        clear_search_highlights(self.textbox)
        self._update_count_ui()

        if restore_focus:
            try:
                if self.textbox.winfo_exists():
                    self.textbox._textbox.focus_set()
            except Exception:
                pass

        if was_open and self._on_close is not None:
            try:
                self._on_close()
            except Exception:
                pass

    def set_query(self, text: str, run_search: bool = True):
        """Define o termo de pesquisa programaticamente."""
        self._cancel_debounce()
        try:
            self.entry_query.delete(0, "end")
            if text:
                self.entry_query.insert(0, text)
        except Exception:
            pass
        self._last_query = text or ""
        if run_search:
            self.find(self._last_query, keep_position=False)

    def find(
        self,
        query: Optional[str] = None,
        keep_position: bool = False,
        move_cursor: bool = True,
    ) -> List[Tuple[str, str]]:
        """
        Executa a pesquisa no conteúdo da nota, destaca todas as ocorrências e
        posiciona na ocorrência correspondente.
        """
        term = self.query if query is None else query
        self._last_query = term

        if not term:
            self.matches = []
            self.current_index = -1
            clear_search_highlights(self.textbox)
            self._update_count_ui()
            return []

        self.matches = highlight_search_matches(self.textbox, term, exact_phrase=True)
        if not self.matches:
            self.current_index = -1
            self._update_count_ui()
            return []

        if keep_position and self.current_index >= 0:
            target_idx = min(self.current_index, len(self.matches) - 1)
        else:
            target_idx = self._find_first_index_from_cursor()

        self.current_index = focus_search_match(
            self.textbox,
            self.matches,
            target_idx,
            move_cursor=move_cursor,
        )
        self._update_count_ui()
        return self.matches

    def next_match(self) -> int:
        """Avança para a próxima ocorrência (com retorno cíclico ao início)."""
        if not self.is_open:
            return -1
        term = self.query
        if not term:
            return -1
        if not self.matches:
            self.find(term, keep_position=False)
            return self.current_index

        next_idx = 0 if self.current_index < 0 else (self.current_index + 1) % len(self.matches)
        self.current_index = focus_search_match(self.textbox, self.matches, next_idx, move_cursor=True)
        self._update_count_ui()
        return self.current_index

    def prev_match(self) -> int:
        """Retorna para a ocorrência anterior (com retorno cíclico ao final)."""
        if not self.is_open:
            return -1
        term = self.query
        if not term:
            return -1
        if not self.matches:
            self.find(term, keep_position=False)
            return self.current_index

        prev_idx = (len(self.matches) - 1) if self.current_index <= 0 else (self.current_index - 1)
        self.current_index = focus_search_match(self.textbox, self.matches, prev_idx, move_cursor=True)
        self._update_count_ui()
        return self.current_index

    def refresh_if_open(self):
        """
        Atualiza destaques e contagem quando o conteúdo da nota é editado enquanto
        a barra está aberta, sem roubar o foco nem deslocar o cursor do usuário.
        """
        if not self.is_open:
            return
        self._schedule_find(keep_position=True, move_cursor=False)

    def on_document_changed(self):
        """
        Sincroniza a barra quando o usuário troca de nota ou de data.
        Se a barra estiver aberta com um termo, reexecuta a busca no novo texto;
        caso contrário garante que não restem destaques antigos.
        """
        self._cancel_debounce()
        if not self.is_open:
            self.matches = []
            self.current_index = -1
            clear_search_highlights(self.textbox)
            return

        term = self.query
        if term:
            self.find(term, keep_position=False, move_cursor=False)
        else:
            self.matches = []
            self.current_index = -1
            clear_search_highlights(self.textbox)
            self._update_count_ui()

    # =========================================================================
    # Utilitários Internos e Eventos
    # =========================================================================

    def _focus_and_select_query(self):
        try:
            self.entry_query.focus_set()
            raw = self.entry_query._entry
            raw.selection_range(0, "end")
            raw.icursor("end")
        except Exception:
            pass

    def _on_ctrl_f_inside_entry(self, _event=None):
        self._focus_and_select_query()
        return "break"

    def _on_enter_pressed(self, _event=None):
        # Se o conteúdo mudou antes do debounce disparar, sincroniza antes de avançar
        if self._debounce_timer_id is not None or self.query != self._last_query:
            self._cancel_debounce()
            self.find(self.query, keep_position=False)
        else:
            self.next_match()
        return "break"

    def _on_shift_enter_pressed(self, _event=None):
        if self._debounce_timer_id is not None or self.query != self._last_query:
            self._cancel_debounce()
            self.find(self.query, keep_position=False)
        else:
            self.prev_match()
        return "break"

    def _on_entry_key_release(self, event=None):
        keysym = getattr(event, "keysym", "") if event is not None else ""
        if keysym in (
            "Return", "KP_Enter", "Escape", "F3",
            "Shift_L", "Shift_R", "Control_L", "Control_R", "Alt_L", "Alt_R",
            "Left", "Right", "Up", "Down", "Home", "End", "Tab",
        ):
            return
        self._on_entry_text_changed()

    def _on_entry_text_changed(self):
        if not self.is_open:
            return
        current = self.query
        if current == self._last_query:
            return
        self._schedule_find(keep_position=False, move_cursor=True)

    def _cancel_debounce(self):
        if self._debounce_timer_id is not None:
            try:
                self.after_cancel(self._debounce_timer_id)
            except Exception:
                pass
            self._debounce_timer_id = None

    def _schedule_find(self, keep_position: bool, move_cursor: bool):
        self._cancel_debounce()
        try:
            tb = self.textbox._textbox
            text_len = len(tb.get("1.0", "end-1c"))
        except Exception:
            text_len = 0

        if text_len > self.LARGE_TEXT_THRESHOLD:
            try:
                if self.winfo_exists():
                    self._debounce_timer_id = self.after(
                        self.DEBOUNCE_LARGE_MS,
                        lambda: self._run_scheduled_find(keep_position, move_cursor),
                    )
                    return
            except Exception:
                pass

        self.find(self.query, keep_position=keep_position, move_cursor=move_cursor)

    def _run_scheduled_find(self, keep_position: bool, move_cursor: bool):
        self._debounce_timer_id = None
        if not self.is_open:
            return
        try:
            if not self.winfo_exists():
                return
        except Exception:
            return
        self.find(self.query, keep_position=keep_position, move_cursor=move_cursor)

    def _find_first_index_from_cursor(self) -> int:
        """Retorna o índice da primeira ocorrência a partir do cursor atual (ou 0)."""
        if not self.matches:
            return -1
        try:
            tb = self.textbox._textbox
            cursor_idx = tb.index("insert")
            for idx, (s_idx, _e_idx) in enumerate(self.matches):
                if tb.compare(s_idx, ">=", cursor_idx):
                    return idx
        except Exception:
            pass
        return 0

    def _update_nav_buttons_state(self):
        has_matches = bool(self.matches)
        state = "normal" if has_matches else "disabled"
        try:
            self.btn_prev.configure(state=state)
            self.btn_next.configure(state=state)
        except Exception:
            pass

    def _update_count_ui(self):
        term = self.query
        total = len(self.matches)
        try:
            if not term:
                self.lbl_count.configure(text="", text_color=config.COLORS["text_muted"])
                self.entry_query.configure(border_color=config.COLORS["border_dark"])
            elif total == 0:
                self.lbl_count.configure(text="0 resultados", text_color=config.COLORS["danger"])
                self.entry_query.configure(border_color=config.COLORS["danger"])
            else:
                curr = max(1, self.current_index + 1)
                self.lbl_count.configure(
                    text=f"{curr} de {total}",
                    text_color=config.COLORS["text_dark"],
                )
                self.entry_query.configure(border_color=config.COLORS["border_dark"])
        except Exception:
            pass
        self._update_nav_buttons_state()
