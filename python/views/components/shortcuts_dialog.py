"""
Janela modal informativa "Atalhos do Sistema".
Exibe todos os atalhos de teclado implementados no aplicativo, organizados por
módulo/funcionalidade, com pesquisa instantânea por tecla ou descrição.
"""

import tkinter as tk
from typing import Dict, List, Optional, Tuple
import customtkinter as ctk

import config
from utils.shortcuts_registry import (
    ShortcutEntry,
    filter_shortcuts,
    get_registered_shortcuts,
    group_shortcuts_by_category,
)
from utils.window_utils import center_modal_on_parent


class ShortcutsDialog(ctk.CTkToplevel):
    """
    Janela centralizada e somente informativa com a legenda completa de atalhos do sistema.
    Inclui campo de pesquisa em tempo real por funcionalidade ou combinação de teclas.
    """

    def __init__(
        self,
        parent,
        shortcuts: Optional[List[ShortcutEntry]] = None,
    ):
        super().__init__(parent)
        self.title("Atalhos do Sistema")
        self.resizable(True, True)
        self.minsize(560, 440)
        self.transient(parent)
        self.grab_set()

        center_modal_on_parent(self, parent, 720, 580)

        self._all_shortcuts: List[ShortcutEntry] = (
            list(shortcuts) if shortcuts is not None else get_registered_shortcuts()
        )
        self._filtered_shortcuts: List[ShortcutEntry] = list(self._all_shortcuts)
        self._desc_labels: List[tk.Label] = []
        self._last_viewport_width: int = 0
        self._resize_job_id: Optional[str] = None
        self._search_var = tk.StringVar(value="")

        self._build_ui()
        self._render_shortcuts()

        # Permite fechar facilmente com Esc e retornar à tela anterior sem afetar edições
        self.bind("<Escape>", lambda _e: self.destroy())
        self.after(60, self._focus_search_safe)

    @staticmethod
    def _resolve_color(color_val, is_dark: bool) -> str:
        if isinstance(color_val, (tuple, list)):
            return color_val[1 if is_dark else 0]
        return str(color_val)

    def _get_palette(self) -> Dict[str, str]:
        is_dark = ctk.get_appearance_mode() == "Dark"
        return {
            "surface": self._resolve_color(config.COLORS["sidebar"], is_dark),
            "card_bg": self._resolve_color(config.COLORS["card_dark"], is_dark),
            "row_alt": "#162032" if is_dark else "#F8FAFC",
            "border": self._resolve_color(config.COLORS["border_dark"], is_dark),
            "text": self._resolve_color(config.COLORS["text_dark"], is_dark),
            "muted": self._resolve_color(config.COLORS["text_muted"], is_dark),
            "primary": self._resolve_color(config.COLORS["primary"], is_dark),
            "key_bg": "#334155" if is_dark else "#E2E8F0",
            "key_border": "#475569" if is_dark else "#CBD5E1",
            "key_fg": "#F8FAFC" if is_dark else "#0F172A",
            "header_bg": "#1E293B" if is_dark else "#EEF2FF",
        }

    def _focus_search_safe(self):
        try:
            if self.winfo_exists() and self.entry_search.winfo_exists():
                self.entry_search.focus_set()
        except Exception:
            pass

    def _build_ui(self):
        self.container = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.container.pack(fill="both", expand=True, padx=16, pady=16)

        # 1. Cabeçalho
        header = ctk.CTkFrame(self.container, fg_color="transparent")
        header.pack(fill="x", padx=16, pady=(16, 10))

        left_header = ctk.CTkFrame(header, fg_color="transparent")
        left_header.pack(side="left", fill="x", expand=True)

        lbl_badge = ctk.CTkLabel(
            left_header,
            text="⌨️ ATALHOS DO SISTEMA",
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["primary"],
            text_color="#FFFFFF",
            corner_radius=6,
            padx=10,
            pady=3,
        )
        lbl_badge.pack(anchor="w")

        lbl_sub = ctk.CTkLabel(
            left_header,
            text="Consulte todas as combinações de teclas disponíveis no aplicativo.",
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        lbl_sub.pack(anchor="w", pady=(5, 0))

        self.lbl_count = ctk.CTkLabel(
            header,
            text="",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="e",
        )
        self.lbl_count.pack(side="right", anchor="ne", pady=(4, 0))

        # 2. Barra de Pesquisa em Tempo Real
        search_bar = ctk.CTkFrame(self.container, fg_color="transparent")
        search_bar.pack(fill="x", padx=16, pady=(0, 10))

        self.btn_clear_search = ctk.CTkButton(
            search_bar,
            text="✕ Limpar",
            width=84,
            height=36,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            state="disabled",
            command=self.clear_search,
        )
        self.btn_clear_search.pack(side="right", padx=(8, 0))

        self.entry_search = ctk.CTkEntry(
            search_bar,
            height=36,
            textvariable=self._search_var,
            placeholder_text="Pesquisar por atalho ou funcionalidade (ex: Ctrl + F, salvar, negrito, dicionário)...",
            font=ctk.CTkFont(size=13),
            corner_radius=8,
        )
        self.entry_search.pack(side="left", fill="x", expand=True)

        # Filtra automaticamente enquanto o usuário digita ou cola
        self._search_var.trace_add("write", self._on_search_changed)

        # 3. Área Rolável com os Atalhos Agrupados por Módulo
        self.scroll = ctk.CTkScrollableFrame(
            self.container,
            corner_radius=10,
            fg_color=config.COLORS["sidebar"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
            scrollbar_button_color=("#CBD5E1", "#334155"),
            scrollbar_button_hover_color=("#94A3B8", "#475569"),
        )
        self.scroll.pack(fill="both", expand=True, padx=16, pady=(0, 12))
        try:
            self.scroll._scrollbar.configure(width=8)
            self.scroll._parent_canvas.bind("<Configure>", self._on_scroll_configure, add="+")
        except Exception:
            pass

        # 4. Rodapé
        footer = ctk.CTkFrame(self.container, fg_color="transparent")
        footer.pack(fill="x", padx=16, pady=(0, 14))

        lbl_hint = ctk.CTkLabel(
            footer,
            text="💡 Janela informativa • Pressione Esc para fechar e voltar à tela anterior",
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        lbl_hint.pack(side="left")

        self.btn_close = ctk.CTkButton(
            footer,
            text="Fechar",
            height=34,
            width=110,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self.destroy,
        )
        self.btn_close.pack(side="right")

    def get_search_query(self) -> str:
        return self._search_var.get()

    def set_search_query(self, text: str) -> None:
        self._search_var.set(text or "")

    def clear_search(self) -> None:
        """Limpa o campo de pesquisa e restaura a exibição completa dos atalhos."""
        self._search_var.set("")
        self._focus_search_safe()

    def _on_search_changed(self, *_args):
        query = self._search_var.get()
        has_text = bool(query.strip())
        try:
            self.btn_clear_search.configure(state="normal" if has_text else "disabled")
        except Exception:
            pass
        self._render_shortcuts()

    def _get_viewport_width(self) -> int:
        try:
            w = int(self.scroll._parent_canvas.winfo_width())
            if w > 80:
                return w
        except Exception:
            pass
        return 620

    def _on_scroll_configure(self, event=None):
        new_w = getattr(event, "width", 0) or self._get_viewport_width()
        if new_w <= 80 or abs(new_w - self._last_viewport_width) < 6:
            return
        if self._resize_job_id is not None:
            try:
                self.after_cancel(self._resize_job_id)
            except Exception:
                pass
        self._resize_job_id = self.after(30, self._update_wraplengths)

    def _update_wraplengths(self):
        self._resize_job_id = None
        if not self._desc_labels:
            return
        viewport_w = self._get_viewport_width()
        self._last_viewport_width = viewport_w
        # Reserva espaço da coluna de teclas (~220px) + margens internas
        desc_wrap = max(210, viewport_w - 270)
        alive: List[tk.Label] = []
        for lbl in self._desc_labels:
            try:
                if not lbl.winfo_exists():
                    continue
                if int(lbl.cget("wraplength") or 0) != desc_wrap:
                    lbl.configure(wraplength=desc_wrap)
                alive.append(lbl)
            except Exception:
                continue
        self._desc_labels = alive

    def _build_keycaps_widget(self, parent: tk.Frame, keys_text: str, row_bg: str, palette: Dict[str, str]):
        """Renderiza a combinação de teclas como badges/teclas visuais (keycaps)."""
        wrapper = tk.Frame(parent, bg=row_bg)

        # Separa alternativas por " / " em linhas próprias quando extensas para manter alinhamento limpo
        alternatives = [part.strip() for part in keys_text.split(" / ") if part.strip()]
        for alt_idx, alt in enumerate(alternatives):
            line_frame = tk.Frame(wrapper, bg=row_bg)
            line_frame.pack(anchor="w", pady=(2, 0) if alt_idx > 0 else (0, 0))

            if alt_idx > 0:
                tk.Label(
                    line_frame,
                    text="ou",
                    bg=row_bg,
                    fg=palette["muted"],
                    font=("Segoe UI", 8),
                    padx=2,
                ).pack(side="left", padx=(0, 3))

            # Separa comentário contextual entre parênteses (ex.: "(nas sugestões)")
            suffix = ""
            main_part = alt
            if "(" in alt and alt.endswith(")"):
                idx_p = alt.index("(")
                main_part = alt[:idx_p].strip()
                suffix = alt[idx_p:].strip()

            tokens = [tok.strip() for tok in main_part.split("+") if tok.strip()]
            for tok_idx, tok in enumerate(tokens):
                if tok_idx > 0:
                    tk.Label(
                        line_frame,
                        text="+",
                        bg=row_bg,
                        fg=palette["muted"],
                        font=("Segoe UI", 8, "bold"),
                        padx=2,
                    ).pack(side="left")
                cap = tk.Label(
                    line_frame,
                    text=tok,
                    bg=palette["key_bg"],
                    fg=palette["key_fg"],
                    font=("Segoe UI", 9, "bold"),
                    padx=6,
                    pady=2,
                    highlightbackground=palette["key_border"],
                    highlightthickness=1,
                    bd=0,
                )
                cap.pack(side="left", pady=1)

            if suffix:
                tk.Label(
                    line_frame,
                    text=suffix,
                    bg=row_bg,
                    fg=palette["muted"],
                    font=("Segoe UI", 8),
                    padx=4,
                ).pack(side="left")

        return wrapper

    def _render_shortcuts(self):
        for widget in self.scroll.winfo_children():
            widget.destroy()
        self._desc_labels.clear()

        query = self._search_var.get().strip()
        self._filtered_shortcuts = filter_shortcuts(query, shortcuts=self._all_shortcuts)

        total = len(self._all_shortcuts)
        shown = len(self._filtered_shortcuts)
        if query:
            noun = "atalho encontrado" if shown == 1 else "atalhos encontrados"
            self.lbl_count.configure(text=f"{shown} de {total} {noun}")
        else:
            noun = "atalho disponível" if total == 1 else "atalhos disponíveis"
            self.lbl_count.configure(text=f"{total} {noun}")

        try:
            self.scroll._parent_canvas.yview_moveto(0.0)
        except Exception:
            pass

        palette = self._get_palette()
        self._empty_label: Optional[tk.Label] = None

        if not self._filtered_shortcuts:
            empty_box = tk.Frame(self.scroll, bg=palette["surface"])
            empty_box.pack(fill="both", expand=True, pady=56)

            tk.Label(
                empty_box,
                text="🔎",
                bg=palette["surface"],
                fg=palette["muted"],
                font=("Segoe UI", 32),
            ).pack(pady=(0, 8))

            self._empty_label = tk.Label(
                empty_box,
                text="Nenhum atalho encontrado",
                bg=palette["surface"],
                fg=palette["text"],
                font=("Segoe UI", 13, "bold"),
            )
            self._empty_label.pack(pady=(0, 4))

            tk.Label(
                empty_box,
                text="Tente buscar por outra tecla (ex: Ctrl + F, F5) ou limpe o filtro.",
                bg=palette["surface"],
                fg=palette["muted"],
                font=("Segoe UI", 10),
            ).pack()
            return

        viewport_w = self._get_viewport_width()
        self._last_viewport_width = viewport_w
        desc_wrap = max(210, viewport_w - 270)

        grouped: List[Tuple[str, str, List[ShortcutEntry]]] = group_shortcuts_by_category(
            self._filtered_shortcuts
        )

        for cat_name, cat_icon, entries in grouped:
            section = tk.Frame(
                self.scroll,
                bg=palette["card_bg"],
                highlightbackground=palette["border"],
                highlightthickness=1,
                bd=0,
            )
            section.pack(fill="x", padx=8, pady=(6, 8))

            # Cabeçalho do módulo/categoria
            sec_header = tk.Frame(section, bg=palette["header_bg"])
            sec_header.pack(fill="x")

            tk.Label(
                sec_header,
                text=f"{cat_icon}  {cat_name}",
                bg=palette["header_bg"],
                fg=palette["primary"],
                font=("Segoe UI", 10, "bold"),
                anchor="w",
                padx=12,
                pady=7,
            ).pack(side="left", fill="x", expand=True)

            tk.Label(
                sec_header,
                text=f"{len(entries)}",
                bg=palette["header_bg"],
                fg=palette["muted"],
                font=("Segoe UI", 9, "bold"),
                padx=12,
                pady=7,
            ).pack(side="right")

            # Divisor sutil sob o título da seção
            tk.Frame(section, bg=palette["border"], height=1).pack(fill="x")

            for idx, entry in enumerate(entries):
                row_bg = palette["card_bg"] if idx % 2 == 0 else palette["row_alt"]
                row = tk.Frame(section, bg=row_bg)
                row.pack(fill="x")
                row.grid_columnconfigure(0, weight=0, minsize=210)
                row.grid_columnconfigure(1, weight=1)

                key_cell = tk.Frame(row, bg=row_bg)
                key_cell.grid(row=0, column=0, sticky="nw", padx=(12, 10), pady=8)
                self._build_keycaps_widget(key_cell, entry.keys, row_bg, palette).pack(anchor="w")

                lbl_desc = tk.Label(
                    row,
                    text=entry.description,
                    bg=row_bg,
                    fg=palette["text"],
                    font=("Segoe UI", 10),
                    justify="left",
                    anchor="w",
                    wraplength=desc_wrap,
                )
                lbl_desc.grid(row=0, column=1, sticky="nsew", padx=(0, 12), pady=8)
                self._desc_labels.append(lbl_desc)

    def destroy(self):
        if self._resize_job_id is not None:
            try:
                self.after_cancel(self._resize_job_id)
            except Exception:
                pass
            self._resize_job_id = None
        super().destroy()
