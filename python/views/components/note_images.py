"""
Componentes visuais para exibição, inserção, colagem, visualização ampliada
e exclusão de imagens diretamente dentro do conteúdo das notas (CTkTextbox / tk.Text).

- `ImageViewerDialog`: janela modal de visualização ampliada com zoom e exportação de cópia
- `InlineImageCard`: card embutido inline via `tk.Text.window_create`, respeitando a posição no texto
- `EditorImageManager`: controlador acoplado ao `CTkTextbox` integrado ao `ImageService`,
  `RichTextController` (serialização das posições relativas) e `EditorHistoryManager` (Ctrl+Z/Ctrl+Y).
"""

import logging
import os
import shutil
import tkinter as tk
from tkinter import filedialog
from typing import Any, Callable, Dict, List, Optional, Set, Tuple
import customtkinter as ctk
from PIL import Image, ImageTk

import config
from services.image_service import (
    IMAGE_FILE_DIALOG_TYPES,
    SUPPORTED_IMAGE_EXTENSIONS,
    ImageService,
    normalize_relative_image_path,
)
from utils.editor_history import (
    commit_history_before_action,
    record_history_after_action,
)
from utils.rich_clipboard import (
    FORMAT_HTML,
    compute_pil_rgb_sha256,
    copy_rich_segments_to_system_clipboard,
    copy_single_image_to_system_clipboard,
    extract_segments_from_cf_html,
    has_windows_clipboard_format,
    read_image_bytes_safe,
    read_windows_clipboard_format,
)
from utils.window_utils import center_modal_on_parent

logger = logging.getLogger(__name__)

MAX_INLINE_WIDTH = 520
MAX_INLINE_HEIGHT = 320


def _resolve_color(token, is_dark: bool) -> str:
    if isinstance(token, (tuple, list)):
        return token[1 if is_dark else 0]
    return str(token)


def _format_size_human(num_bytes: int) -> str:
    if num_bytes < 1024:
        return f"{num_bytes} B"
    if num_bytes < 1024 * 1024:
        return f"{num_bytes / 1024:.1f} KB"
    return f"{num_bytes / (1024 * 1024):.2f} MB"


def _is_rich_format_tag(tag_name: str) -> bool:
    return tag_name in ("rt_bold", "rt_italic", "rt_underline", "rt_overstrike") or tag_name.startswith(
        ("rt_family::", "rt_size::")
    )


class ImageViewerDialog(ctk.CTkToplevel):
    """Janela dedicada para visualizar uma imagem da nota em tamanho maior, com zoom e salvar cópia."""

    def __init__(
        self,
        parent,
        abs_path: str,
        display_name: str = "",
        relative_path: str = "",
    ):
        super().__init__(parent.winfo_toplevel())
        self.abs_path = abs_path
        self.display_name = display_name or os.path.basename(abs_path)
        self.relative_path = relative_path
        self._orig_pil: Optional[Image.Image] = None
        self._photo: Optional[ImageTk.PhotoImage] = None
        self._zoom_factor: float = 1.0
        self._fit_mode: bool = True

        self.title(f"🖼️ Visualizar Imagem — {self.display_name}")
        self.geometry("960x700")
        self.minsize(640, 480)
        self.transient(parent.winfo_toplevel())

        self._icon_photo = None
        self._apply_icon()
        self.after(200, self._apply_icon)
        center_modal_on_parent(self, parent.winfo_toplevel(), 960, 700)

        self.protocol("WM_DELETE_WINDOW", self.destroy)
        self.bind("<Escape>", lambda _e: self.destroy())

        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=0)
        self.grid_rowconfigure(1, weight=1)

        # Carrega imagem original
        meta_txt = self.display_name
        if abs_path and os.path.isfile(abs_path):
            try:
                with Image.open(abs_path) as im:
                    self._orig_pil = im.copy()
                w, h = self._orig_pil.size
                sz = _format_size_human(os.path.getsize(abs_path))
                meta_txt = f"🖼️ {self.display_name}   •   {w} × {h} px   •   {sz}"
            except Exception as e:
                logger.warning("Erro ao abrir imagem no visualizador %s: %s", abs_path, e)
                self._orig_pil = None

        # Barra superior de controles
        top_bar = ctk.CTkFrame(
            self,
            corner_radius=10,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        top_bar.grid(row=0, column=0, sticky="ew", padx=14, pady=(12, 8))

        self.lbl_meta = ctk.CTkLabel(
            top_bar,
            text=meta_txt,
            font=ctk.CTkFont(size=13, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_meta.pack(side="left", padx=12, pady=8, fill="x", expand=True)

        controls = ctk.CTkFrame(top_bar, fg_color="transparent")
        controls.pack(side="right", padx=10, pady=6)

        ctk.CTkButton(
            controls,
            text="➖",
            width=32,
            height=28,
            corner_radius=6,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._zoom_out,
        ).pack(side="left", padx=2)

        self.lbl_zoom = ctk.CTkLabel(
            controls,
            text="Ajustar",
            width=58,
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_muted"],
        )
        self.lbl_zoom.pack(side="left", padx=4)

        ctk.CTkButton(
            controls,
            text="➕",
            width=32,
            height=28,
            corner_radius=6,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._zoom_in,
        ).pack(side="left", padx=2)

        ctk.CTkButton(
            controls,
            text="Ajustar",
            width=64,
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._zoom_fit,
        ).pack(side="left", padx=(6, 2))

        ctk.CTkButton(
            controls,
            text="100%",
            width=52,
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._zoom_100,
        ).pack(side="left", padx=2)

        if self._orig_pil is not None:
            self._btn_copy_img = ctk.CTkButton(
                controls,
                text="📋 Copiar",
                width=88,
                height=28,
                corner_radius=6,
                font=ctk.CTkFont(size=11, weight="bold"),
                fg_color=config.COLORS["card_dark_alt"],
                hover_color=config.COLORS["primary"],
                text_color=config.COLORS["button_text"],
                command=self._copy_image,
            )
            self._btn_copy_img.pack(side="left", padx=(8, 2))

            ctk.CTkButton(
                controls,
                text="💾 Salvar cópia",
                width=108,
                height=28,
                corner_radius=6,
                font=ctk.CTkFont(size=11, weight="bold"),
                fg_color=config.COLORS["primary"],
                hover_color=config.COLORS["primary_hover"],
                text_color="#FFFFFF",
                command=self._save_copy,
            ).pack(side="left", padx=(4, 4))

        ctk.CTkButton(
            controls,
            text="Fechar",
            width=72,
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        ).pack(side="left", padx=(4, 0))

        # Área principal com Canvas + scrollbars
        canvas_frame = ctk.CTkFrame(
            self,
            corner_radius=10,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        canvas_frame.grid(row=1, column=0, sticky="nsew", padx=14, pady=(0, 14))
        canvas_frame.grid_columnconfigure(0, weight=1)
        canvas_frame.grid_rowconfigure(0, weight=1)

        is_dark = ctk.get_appearance_mode() == "Dark"
        canvas_bg = _resolve_color(config.COLORS["bg_dark"], is_dark)

        self.canvas = tk.Canvas(
            canvas_frame,
            bg=canvas_bg,
            highlightthickness=0,
            bd=0,
        )
        self.v_scroll = tk.Scrollbar(canvas_frame, orient="vertical", command=self.canvas.yview)
        self.h_scroll = tk.Scrollbar(canvas_frame, orient="horizontal", command=self.canvas.xview)
        self.canvas.configure(yscrollcommand=self.v_scroll.set, xscrollcommand=self.h_scroll.set)

        self.canvas.grid(row=0, column=0, sticky="nsew", padx=(6, 0), pady=(6, 0))
        self.v_scroll.grid(row=0, column=1, sticky="ns", pady=(6, 0))
        self.h_scroll.grid(row=1, column=0, sticky="ew", padx=(6, 0))

        self.canvas.bind("<Configure>", lambda _e: self._render_image() if self._fit_mode else None)
        self.canvas.bind("<MouseWheel>", self._on_mousewheel)

        self.after(30, self._render_image)
        self.lift()
        self.focus_force()

    def _apply_icon(self):
        try:
            if not self.winfo_exists():
                return
            if os.path.isfile(config.ICON_ICO_PATH):
                self.iconbitmap(config.ICON_ICO_PATH)
            if os.path.isfile(config.ICON_PNG_PATH):
                self._icon_photo = tk.PhotoImage(file=config.ICON_PNG_PATH)
                self.wm_iconphoto(False, self._icon_photo)
        except Exception:
            pass

    def _on_mousewheel(self, event):
        if getattr(event, "state", 0) & 0x4:
            if event.delta > 0:
                self._zoom_in()
            else:
                self._zoom_out()
            return "break"
        delta = int(-1 * (event.delta / 120)) if event.delta else 0
        if delta:
            self.canvas.yview_scroll(delta * 3, "units")
        return "break"

    def _zoom_in(self):
        if self._orig_pil is None:
            return
        self._fit_mode = False
        self._zoom_factor = min(4.0, round(self._zoom_factor * 1.25, 2))
        self._render_image()

    def _zoom_out(self):
        if self._orig_pil is None:
            return
        self._fit_mode = False
        self._zoom_factor = max(0.15, round(self._zoom_factor / 1.25, 2))
        self._render_image()

    def _zoom_fit(self):
        self._fit_mode = True
        self._render_image()

    def _zoom_100(self):
        self._fit_mode = False
        self._zoom_factor = 1.0
        self._render_image()

    def _render_image(self):
        if not self.winfo_exists():
            return
        self.canvas.delete("all")
        cw = max(200, self.canvas.winfo_width())
        ch = max(200, self.canvas.winfo_height())

        if self._orig_pil is None:
            is_dark = ctk.get_appearance_mode() == "Dark"
            fg = _resolve_color(config.COLORS["text_muted"], is_dark)
            self.canvas.create_text(
                cw // 2,
                ch // 2,
                text=f"⚠️ Não foi possível carregar a imagem:\n{self.relative_path or self.display_name}",
                fill=fg,
                font=("Segoe UI", 12),
                justify="center",
            )
            return

        ow, oh = self._orig_pil.size
        if self._fit_mode:
            scale = min((cw - 24) / max(1, ow), (ch - 24) / max(1, oh), 1.0)
            self._zoom_factor = max(0.1, scale)
            self.lbl_zoom.configure(text=f"{int(round(self._zoom_factor * 100))}%")
        else:
            self.lbl_zoom.configure(text=f"{int(round(self._zoom_factor * 100))}%")

        tw = max(1, int(round(ow * self._zoom_factor)))
        th = max(1, int(round(oh * self._zoom_factor)))
        if tw == ow and th == oh:
            disp = self._orig_pil
        else:
            resample = getattr(Image, "Resampling", Image).LANCZOS
            disp = self._orig_pil.resize((tw, th), resample)

        self._photo = ImageTk.PhotoImage(disp, master=self)
        x = max(12, (cw - tw) // 2)
        y = max(12, (ch - th) // 2)
        self.canvas.create_image(x, y, anchor="nw", image=self._photo)
        self.canvas.configure(scrollregion=(0, 0, max(cw, tw + 24), max(ch, th + 24)))

    def _copy_image(self):
        if not self.abs_path or not os.path.isfile(self.abs_path):
            return
        ok_sys, rgb_hash = copy_single_image_to_system_clipboard(
            self.abs_path,
            display_name=self.display_name,
        )
        if not ok_sys:
            try:
                self.clipboard_clear()
            except Exception:
                pass
        EditorImageManager.set_single_image_clipboard(
            relative_path=self.relative_path,
            display_name=self.display_name,
            abs_path=self.abs_path,
            dib_hash=rgb_hash,
        )
        if hasattr(self, "_btn_copy_img") and self._btn_copy_img.winfo_exists():
            self._btn_copy_img.configure(text="✅ Copiado")
            self.after(
                1200,
                lambda: self._btn_copy_img.configure(text="📋 Copiar")
                if self.winfo_exists() and self._btn_copy_img.winfo_exists()
                else None,
            )

    def _save_copy(self):
        if not self.abs_path or not os.path.isfile(self.abs_path):
            return
        _, ext = os.path.splitext(self.abs_path)
        ext = ext or ".png"
        suggested = self.display_name if self.display_name.lower().endswith(ext.lower()) else f"{self.display_name}{ext}"
        dest = filedialog.asksaveasfilename(
            parent=self,
            title="Salvar Cópia da Imagem",
            initialfile=suggested,
            defaultextension=ext,
            filetypes=IMAGE_FILE_DIALOG_TYPES,
        )
        if dest:
            try:
                shutil.copy2(self.abs_path, dest)
            except Exception as e:
                logger.warning("Erro ao salvar cópia da imagem: %s", e)


class InlineImageCard(tk.Frame):
    """
    Card embutido dentro do tk.Text que exibe a miniatura nítida da imagem na posição
    exata do conteúdo, com ações rápidas para visualizar em tamanho maior e excluir.
    """

    def __init__(
        self,
        text_widget: tk.Text,
        relative_path: str,
        abs_path: Optional[str],
        display_name: str,
        editable: bool = True,
        on_delete: Optional[Callable[["InlineImageCard"], None]] = None,
        on_copy: Optional[Callable[["InlineImageCard"], None]] = None,
        max_width: int = MAX_INLINE_WIDTH,
        max_height: int = MAX_INLINE_HEIGHT,
    ):
        self._tb = text_widget
        self.relative_path = normalize_relative_image_path(relative_path)
        self.abs_path = abs_path
        self.display_name = (display_name or os.path.basename(self.relative_path) or "imagem").strip()
        self._editable = bool(editable)
        self._on_delete = on_delete
        self._on_copy = on_copy
        self._max_width = max_width
        self._max_height = max_height
        self._photo_image: Optional[ImageTk.PhotoImage] = None
        self._orig_dims: Tuple[int, int] = (0, 0)
        self.image_loaded: bool = False

        is_dark = ctk.get_appearance_mode() == "Dark"
        card_bg = _resolve_color(config.COLORS["card_dark_alt"], is_dark)
        border_col = _resolve_color(config.COLORS["border_dark"], is_dark)

        super().__init__(
            text_widget,
            bg=card_bg,
            highlightthickness=1,
            highlightbackground=border_col,
            highlightcolor=border_col,
            bd=0,
            padx=6,
            pady=6,
        )

        self._img_label = tk.Label(self, bg=card_bg, bd=0, cursor="hand2")
        self._img_label.pack(side="top", anchor="w")

        self._footer = tk.Frame(self, bg=card_bg, bd=0)
        self._footer.pack(side="top", fill="x", pady=(5, 0))

        self._lbl_caption = tk.Label(
            self._footer,
            text="",
            bg=card_bg,
            font=("Segoe UI", 9),
            anchor="w",
        )
        self._lbl_caption.pack(side="left", padx=(2, 8))

        self._btn_delete = tk.Button(
            self._footer,
            text="🗑️ Excluir",
            relief="flat",
            bd=0,
            padx=8,
            pady=2,
            cursor="hand2",
            font=("Segoe UI", 9, "bold"),
            command=self._handle_delete_clicked,
        )

        self._btn_view = tk.Button(
            self._footer,
            text="🔍 Visualizar",
            relief="flat",
            bd=0,
            padx=8,
            pady=2,
            cursor="hand2",
            font=("Segoe UI", 9, "bold"),
            command=self.open_viewer,
        )

        self._btn_copy = tk.Button(
            self._footer,
            text="📋 Copiar",
            relief="flat",
            bd=0,
            padx=8,
            pady=2,
            cursor="hand2",
            font=("Segoe UI", 9, "bold"),
            command=self._handle_copy_clicked,
        )

        self._load_thumbnail()
        self._pack_action_buttons()
        self.apply_theme()

        # Eventos interativos (visualizar, menu de contexto e scroll fluido)
        self._img_label.bind("<Button-1>", lambda _e: self.open_viewer())
        self._img_label.bind("<Double-Button-1>", lambda _e: self.open_viewer())
        for w in (
            self,
            self._img_label,
            self._footer,
            self._lbl_caption,
            self._btn_copy,
            self._btn_view,
            self._btn_delete,
        ):
            w.bind("<MouseWheel>", self._forward_mousewheel)
            w.bind("<Button-3>", self._show_context_menu)
            w.bind("<Button-2>", self._show_context_menu)

    def _load_thumbnail(self):
        if self.abs_path and os.path.isfile(self.abs_path):
            try:
                with Image.open(self.abs_path) as im:
                    ow, oh = im.size
                    self._orig_dims = (ow, oh)
                    scale = min(self._max_width / max(1, ow), self._max_height / max(1, oh), 1.0)
                    tw = max(1, int(round(ow * scale)))
                    th = max(1, int(round(oh * scale)))
                    if tw < ow or th < oh:
                        resample = getattr(Image, "Resampling", Image).LANCZOS
                        thumb = im.resize((tw, th), resample)
                    else:
                        thumb = im.copy()
                self._photo_image = ImageTk.PhotoImage(thumb, master=self._tb)
                self._img_label.configure(image=self._photo_image, text="")
                self.image_loaded = True
                short_name = self.display_name if len(self.display_name) <= 36 else f"{self.display_name[:33]}..."
                self._lbl_caption.configure(text=f"🖼️ {short_name} ({ow}×{oh})")
                return
            except Exception as e:
                logger.warning("Falha ao renderizar miniatura %s: %s", self.abs_path, e)

        self.image_loaded = False
        self._photo_image = None
        self._img_label.configure(
            image="",
            text=f"⚠️ Imagem não encontrada\n{self.relative_path}",
            font=("Segoe UI", 10, "italic"),
            padx=18,
            pady=14,
            justify="center",
        )
        self._lbl_caption.configure(text=f"🖼️ {self.display_name} (ausente)")

    def _pack_action_buttons(self):
        self._btn_delete.pack_forget()
        self._btn_view.pack_forget()
        self._btn_copy.pack_forget()
        if self._editable:
            self._btn_delete.pack(side="right", padx=(4, 0))
        self._btn_view.pack(side="right", padx=(4, 0))
        self._btn_copy.pack(side="right", padx=(4, 0))

    def set_editable(self, editable: bool):
        self._editable = bool(editable)
        if self.winfo_exists():
            self._pack_action_buttons()

    def apply_theme(self):
        try:
            if not self.winfo_exists():
                return
            is_dark = ctk.get_appearance_mode() == "Dark"
            card_bg = _resolve_color(config.COLORS["card_dark_alt"], is_dark)
            btn_bg = _resolve_color(config.COLORS["card_dark"], is_dark)
            border_col = _resolve_color(config.COLORS["border_dark"], is_dark)
            fg_muted = _resolve_color(config.COLORS["text_muted"], is_dark)
            fg_text = _resolve_color(config.COLORS["text_dark"], is_dark)
            primary_col = _resolve_color(config.COLORS["primary"], is_dark)
            danger_col = _resolve_color(config.COLORS["danger"], is_dark)

            self.configure(bg=card_bg, highlightbackground=border_col, highlightcolor=border_col)
            self._img_label.configure(bg=card_bg, fg=fg_muted)
            self._footer.configure(bg=card_bg)
            self._lbl_caption.configure(bg=card_bg, fg=fg_muted)
            self._btn_copy.configure(
                bg=btn_bg,
                fg=fg_text,
                activebackground=primary_col,
                activeforeground="#FFFFFF",
            )
            self._btn_view.configure(
                bg=btn_bg,
                fg=fg_text,
                activebackground=primary_col,
                activeforeground="#FFFFFF",
            )
            self._btn_delete.configure(
                bg=btn_bg,
                fg=danger_col,
                activebackground=danger_col,
                activeforeground="#FFFFFF",
            )
        except Exception:
            pass

    def _forward_mousewheel(self, event):
        try:
            delta = int(-1 * (event.delta / 120)) if event.delta else 0
            if delta != 0:
                self._tb.yview_scroll(delta * 3, "units")
            return "break"
        except Exception:
            return None

    def open_viewer(self):
        if not self.abs_path:
            return
        try:
            ImageViewerDialog(
                parent=self._tb,
                abs_path=self.abs_path,
                display_name=self.display_name,
                relative_path=self.relative_path,
            )
        except Exception as e:
            logger.warning("Erro ao abrir visualizador de imagem: %s", e)

    def _save_copy(self):
        if not self.abs_path or not os.path.isfile(self.abs_path):
            return
        _, ext = os.path.splitext(self.abs_path)
        ext = ext or ".png"
        suggested = self.display_name if self.display_name.lower().endswith(ext.lower()) else f"{self.display_name}{ext}"
        dest = filedialog.asksaveasfilename(
            parent=self._tb.winfo_toplevel(),
            title="Salvar Cópia da Imagem",
            initialfile=suggested,
            defaultextension=ext,
            filetypes=IMAGE_FILE_DIALOG_TYPES,
        )
        if dest:
            try:
                shutil.copy2(self.abs_path, dest)
            except Exception as e:
                logger.warning("Erro ao exportar cópia da imagem: %s", e)

    def _handle_copy_clicked(self):
        if self._on_copy is not None:
            self._on_copy(self)
        elif self.abs_path and os.path.isfile(self.abs_path):
            ok_sys, rgb_hash = copy_single_image_to_system_clipboard(
                self.abs_path,
                display_name=self.display_name,
            )
            if not ok_sys:
                try:
                    self._tb.clipboard_clear()
                except Exception:
                    pass
            EditorImageManager.set_single_image_clipboard(
                relative_path=self.relative_path,
                display_name=self.display_name,
                abs_path=self.abs_path,
                dib_hash=rgb_hash,
            )
        if self.winfo_exists() and self._btn_copy.winfo_exists():
            self._btn_copy.configure(text="✅ Copiado")
            self.after(
                1000,
                lambda: self._btn_copy.configure(text="📋 Copiar")
                if self.winfo_exists() and self._btn_copy.winfo_exists()
                else None,
            )
        try:
            self._tb.focus_set()
        except Exception:
            pass

    def _handle_delete_clicked(self):
        if self._editable and self._on_delete is not None:
            self._on_delete(self)

    def _show_context_menu(self, event):
        try:
            is_dark = ctk.get_appearance_mode() == "Dark"
            menu_bg = _resolve_color(config.COLORS["card_dark"], is_dark)
            menu_fg = _resolve_color(config.COLORS["text_dark"], is_dark)
            active_bg = _resolve_color(config.COLORS["primary"], is_dark)

            menu = tk.Menu(
                self,
                tearoff=0,
                bg=menu_bg,
                fg=menu_fg,
                activebackground=active_bg,
                activeforeground="#FFFFFF",
                font=("Segoe UI", 10),
                relief="flat",
                bd=1,
            )
            menu.add_command(label="🔍 Visualizar em tamanho maior", command=self.open_viewer)
            menu.add_command(label="📋 Copiar imagem", command=self._handle_copy_clicked)
            if self.abs_path and os.path.isfile(self.abs_path):
                menu.add_command(label="💾 Salvar cópia...", command=self._save_copy)
            if self._editable:
                menu.add_separator()
                menu.add_command(label="🗑️ Excluir imagem da nota", command=self._handle_delete_clicked)
            try:
                menu.tk_popup(event.x_root, event.y_root)
            finally:
                menu.grab_release()
        except Exception:
            pass
        return "break"


class EditorImageManager:
    """
    Controla todas as imagens inline embutidas em um CTkTextbox, mantendo:
    - Inserção de imagens selecionadas do computador ou coladas da área de transferência (Ctrl+V)
    - Cópia e recorte rico (Ctrl+C / Ctrl+X / Ctrl+V) preservando texto, formatação e imagens nas posições exatas
    - Serialização precisa da posição (linha.coluna) + caminho relativo para `formatting_json`
    - Integração transparente com `RichTextController` e `EditorHistoryManager` (Ctrl+Z / Ctrl+Y)
    - Proteção de caminhos pendentes durante edição e limpeza ao descartar alterações.
    """

    # Área de transferência rica compartilhada entre todos os editores/leitores da sessão
    _RICH_CLIPBOARD: Optional[Dict[str, Any]] = None

    def __init__(
        self,
        ctk_textbox: ctk.CTkTextbox,
        image_service: ImageService,
        on_change_callback: Optional[Callable[[], None]] = None,
        read_only: bool = False,
        max_width: int = MAX_INLINE_WIDTH,
        max_height: int = MAX_INLINE_HEIGHT,
    ):
        self.ctk_textbox = ctk_textbox
        self.tb = ctk_textbox._textbox
        self.image_service = image_service
        self.on_change_callback = on_change_callback
        self.read_only = bool(read_only)
        self.max_width = max_width
        self.max_height = max_height

        # Registra referência no CTkTextbox para RichTextController e EditorHistoryManager
        self.ctk_textbox._image_manager = self

        # Mapeia nome interno do widget Tk (str(card)) -> InlineImageCard
        self._cards: Dict[str, InlineImageCard] = {}
        # Caminhos inseridos na sessão de edição atual ainda não confirmados no banco
        self._session_added_paths: Set[str] = set()

        # Intercepta Ctrl+C / Ctrl+X (eventos virtuais <<Copy>> e <<Cut>>) para incluir imagens junto com o texto
        self.tb.bind("<<Copy>>", self._on_copy_event)
        self.tb.bind("<<Cut>>", self._on_cut_event)

    @classmethod
    def clear_rich_clipboard(cls) -> None:
        cls._RICH_CLIPBOARD = None

    @classmethod
    def set_single_image_clipboard(
        cls,
        relative_path: str,
        display_name: str,
        abs_path: Optional[str],
        dib_hash: str = "",
    ) -> None:
        rel = normalize_relative_image_path(relative_path)
        raw_bytes = read_image_bytes_safe(abs_path)
        cls._RICH_CLIPBOARD = {
            "plain_text": "",
            "only_image": True,
            "dib_hash": dib_hash,
            "segments": [
                {
                    "type": "image",
                    "path": rel,
                    "name": display_name or os.path.basename(rel) or "imagem.png",
                    "abs_path": abs_path or "",
                    "raw_bytes": raw_bytes,
                    "align": "left",
                }
            ],
        }

    def _notify_changed(self):
        if self.on_change_callback is not None:
            try:
                self.on_change_callback()
            except Exception:
                pass

    def set_editable(self, editable: bool):
        self.read_only = not bool(editable)
        self._prune_dead_cards()
        for card in self._cards.values():
            card.set_editable(not self.read_only)

    def apply_theme(self):
        self._prune_dead_cards()
        for card in self._cards.values():
            card.apply_theme()

    def _prune_dead_cards(self):
        try:
            active_wins = set(self.tb.window_names())
        except Exception:
            active_wins = set()
        dead = [
            key
            for key, card in self._cards.items()
            if key not in active_wins or not card.winfo_exists()
        ]
        for k in dead:
            self._cards.pop(k, None)

    def clear(self, release_pending: bool = False):
        """Remove todos os cards inline do editor (usado ao trocar ou resetar nota)."""
        for card in list(self._cards.values()):
            try:
                if card.winfo_exists():
                    card.destroy()
            except Exception:
                pass
        self._cards.clear()

        if release_pending and self._session_added_paths:
            self.image_service.unregister_pending_paths(self._session_added_paths)
            self._session_added_paths.clear()

    def on_document_saved(self):
        """
        Chamado após salvar a nota: libera proteção temporária dos caminhos da sessão
        e limpa qualquer imagem inserida na sessão que acabou removida antes de salvar.
        """
        if self._session_added_paths:
            paths = set(self._session_added_paths)
            self._session_added_paths.clear()
            self.image_service.unregister_pending_paths(paths)
            active_now = {s["path"] for s in self.serialize_images()}
            if paths - active_now:
                try:
                    self.image_service.cleanup_unlinked_images()
                except Exception as e:
                    logger.warning("Aviso ao limpar imagens removidas antes do salvamento: %s", e)

    def on_document_discarded(self):
        """
        Chamado quando o usuário descarta edições não salvas: libera caminhos inseridos
        no rascunho e limpa eventuais arquivos órfãos sem vínculo em nenhuma nota.
        """
        if self._session_added_paths:
            paths = set(self._session_added_paths)
            self._session_added_paths.clear()
            self.image_service.unregister_pending_paths(paths)
            try:
                self.image_service.cleanup_unlinked_images()
            except Exception as e:
                logger.warning("Aviso ao limpar imagens de rascunho descartado: %s", e)

    # ==========================================================================
    # Inserção e exclusão de imagens
    # ==========================================================================

    def insert_image_from_file(self, file_path: str) -> Dict[str, Any]:
        """Importa uma imagem do disco e a insere inline na posição atual do cursor."""
        meta = self.image_service.import_image_file(file_path)
        self.insert_stored_image(meta, record_history=True)
        return meta

    def insert_images_via_dialog(self, parent) -> List[Dict[str, Any]]:
        """Abre seletor de arquivos do computador e insere uma ou mais imagens na nota."""
        if self.read_only:
            return []
        file_paths = filedialog.askopenfilenames(
            parent=parent,
            title="Selecionar Imagens para Inserir na Nota",
            filetypes=IMAGE_FILE_DIALOG_TYPES,
        )
        if not file_paths:
            return []

        inserted: List[Dict[str, Any]] = []
        errors: List[str] = []
        for fpath in file_paths:
            try:
                meta = self.insert_image_from_file(fpath)
                inserted.append(meta)
            except Exception as e:
                errors.append(f"{os.path.basename(fpath)}: {e}")

        if errors:
            from views.components.dialogs import show_message
            show_message(
                parent,
                "Aviso ao Inserir Imagem",
                "Algumas imagens não puderam ser inseridas:\n\n" + "\n".join(errors),
                kind="warning",
            )
        return inserted

    # ==========================================================================
    # Copiar, recortar e colar misto (texto + formatação + imagens inline)
    # ==========================================================================

    def _has_card_in_range(self, start_idx: str, end_idx: str) -> bool:
        """Verifica rapidamente em O(num_imagens) se há alguma imagem dentro de [start_idx, end_idx)."""
        self._prune_dead_cards()
        if not self._cards:
            return False
        for win_name in self._cards:
            try:
                w_idx = self.tb.index(win_name)
                if self.tb.compare(w_idx, ">=", start_idx) and self.tb.compare(w_idx, "<", end_idx):
                    return True
            except Exception:
                continue
        return False

    def _get_tag_align_map(self) -> Dict[str, str]:
        """Mapeia tags do tk.Text que possuam alinhamento explícito (`center` / `right`)."""
        align_map: Dict[str, str] = {}
        try:
            for tag in self.tb.tag_names():
                try:
                    j = str(self.tb.tag_cget(tag, "justify") or "").strip().lower()
                except Exception:
                    j = ""
                if j in ("center", "right"):
                    align_map[tag] = j
        except Exception:
            pass
        return align_map

    def _has_rich_formatting_in_range(self, start_idx: str, end_idx: str) -> bool:
        """Verifica rapidamente se o intervalo [start_idx, end_idx) contém tags de formatação rica, lista ou alinhamento."""
        try:
            candidate_tags = [
                t for t in self.tb.tag_names()
                if _is_rich_format_tag(t) or t.startswith("rt_list_lvl::")
            ]
            align_map = self._get_tag_align_map()
            candidate_tags.extend(t for t in align_map if t not in candidate_tags)
            if not candidate_tags:
                return False

            start_tags = set(self.tb.tag_names(start_idx))
            for t in candidate_tags:
                if t in start_tags:
                    return True
                try:
                    if self.tb.tag_nextrange(t, start_idx, end_idx):
                        return True
                except Exception:
                    continue
        except Exception:
            pass
        return False

    def _get_base_font_spec(self) -> Tuple[str, int]:
        rich_text = getattr(self.ctk_textbox, "_rich_text", None)
        if rich_text is not None:
            fam = str(getattr(rich_text, "base_family", "Segoe UI") or "Segoe UI")
            try:
                sz = int(getattr(rich_text, "base_size", 15) or 15)
            except Exception:
                sz = 15
            return (fam, sz)
        return ("Segoe UI", 15)

    def copy_card(self, card: InlineImageCard) -> bool:
        """
        Copia uma única imagem para o clipboard do Windows em todos os formatos compatíveis
        (`CF_DIB`, `PNG`, `Rich Text Format` e `HTML Format`) e para o clipboard interno.
        """
        abs_path = card.abs_path or self.image_service.resolve_absolute_path(card.relative_path)
        ok_sys, dib_hash = copy_single_image_to_system_clipboard(
            abs_path,
            display_name=card.display_name,
        )
        if not ok_sys:
            try:
                self.tb.clipboard_clear()
            except Exception:
                pass
        EditorImageManager.set_single_image_clipboard(
            relative_path=card.relative_path,
            display_name=card.display_name,
            abs_path=abs_path,
            dib_hash=dib_hash,
        )
        return True

    def copy_range(self, start_idx: str, end_idx: str) -> bool:
        """
        Copia o intervalo [start_idx, end_idx) preservando texto, formatação rica, alinhamento
        e todas as imagens inline em ordem exata — gravando simultaneamente os formatos nativos
        do Windows (`Rich Text Format`, `HTML Format` com imagens embutidas e `CF_UNICODETEXT`,
        ou `CF_DIB` + `PNG` + `Rich Text Format` + `HTML Format` quando apenas 1 imagem é selecionada).
        Funciona tanto em modo edição quanto somente leitura.
        """
        try:
            s_idx = self.tb.index(start_idx)
            e_idx = self.tb.index(end_idx)
            # Evita incluir o newline sentinela final do tk.Text (ex.: após Ctrl+A)
            if self.tb.compare(e_idx, ">", "end-1c"):
                e_idx = self.tb.index("end-1c")
            if self.tb.compare(s_idx, ">=", e_idx):
                return False
        except Exception:
            return False

        plain_text = self.tb.get(s_idx, e_idx)
        if "\r" in plain_text:
            plain_text = plain_text.replace("\r\n", "\n").replace("\r", "\n")

        has_images = self._has_card_in_range(s_idx, e_idx)
        has_rich_fmt = False
        if not has_images and len(plain_text) <= 200_000:
            has_rich_fmt = self._has_rich_formatting_in_range(s_idx, e_idx)

        # Caminho rápido O(1) para texto puro sem imagens e sem formatação rica
        if not has_images and not has_rich_fmt:
            EditorImageManager._RICH_CLIPBOARD = None
            try:
                self.tb.clipboard_clear()
                if plain_text:
                    self.tb.clipboard_append(plain_text)
            except Exception:
                pass
            return True

        # Há imagens e/ou formatação rica: captura segmentos ordenados de texto + tags + alinhamento + imagens
        align_map = self._get_tag_align_map()
        try:
            initial_tags = self.tb.tag_names(s_idx)
            active_tags: Set[str] = {t for t in initial_tags if _is_rich_format_tag(t)}
            active_aligns: List[str] = [align_map[t] for t in initial_tags if t in align_map]
        except Exception:
            active_tags = set()
            active_aligns = []

        segments: List[Dict[str, Any]] = []
        try:
            dumped = self.tb.dump(s_idx, e_idx, text=True, window=True, tag=True)
        except Exception:
            dumped = []

        for key, val, _pos in dumped:
            if key == "tagon":
                if _is_rich_format_tag(val):
                    active_tags.add(val)
                if val in align_map:
                    active_aligns.append(align_map[val])
            elif key == "tagoff":
                active_tags.discard(val)
                if val in align_map:
                    try:
                        active_aligns.remove(align_map[val])
                    except ValueError:
                        pass
            elif key == "text":
                if not val:
                    continue
                txt = val.replace("\r\n", "\n").replace("\r", "\n") if "\r" in val else val
                tags_tuple = tuple(sorted(active_tags))
                cur_align = active_aligns[-1] if active_aligns else "left"
                if (
                    segments
                    and segments[-1]["type"] == "text"
                    and segments[-1]["tags"] == tags_tuple
                    and segments[-1].get("align", "left") == cur_align
                ):
                    segments[-1]["text"] += txt
                else:
                    segments.append(
                        {"type": "text", "text": txt, "tags": tags_tuple, "align": cur_align}
                    )
            elif key == "window":
                card = self._cards.get(str(val))
                if card is None:
                    continue
                abs_path = card.abs_path or self.image_service.resolve_absolute_path(card.relative_path)
                raw_bytes = read_image_bytes_safe(abs_path)
                cur_align = active_aligns[-1] if active_aligns else "left"
                segments.append(
                    {
                        "type": "image",
                        "path": card.relative_path,
                        "name": card.display_name,
                        "abs_path": abs_path or "",
                        "raw_bytes": raw_bytes,
                        "align": cur_align,
                    }
                )

        image_segments = [seg for seg in segments if seg["type"] == "image"]
        if not image_segments and not has_rich_fmt:
            EditorImageManager._RICH_CLIPBOARD = None
            try:
                self.tb.clipboard_clear()
                if plain_text:
                    self.tb.clipboard_append(plain_text)
            except Exception:
                pass
            return True

        # Seleção contendo exclusivamente 1 imagem (sem texto visível): envia CF_DIB + PNG + RTF + HTML
        if plain_text.strip() == "" and len(image_segments) == 1:
            img_seg = image_segments[0]
            ok_sys, dib_hash = copy_single_image_to_system_clipboard(
                img_seg.get("abs_path"),
                display_name=img_seg.get("name") or "imagem.png",
                raw_bytes=img_seg.get("raw_bytes"),
            )
            if not ok_sys:
                try:
                    self.tb.clipboard_clear()
                except Exception:
                    pass
            EditorImageManager._RICH_CLIPBOARD = {
                "plain_text": "",
                "only_image": True,
                "dib_hash": dib_hash,
                "segments": [img_seg],
            }
            return True

        # Seleção mista (texto + imagens, múltiplas imagens ou texto formatado rico):
        # grava Rich Text Format (Word/Office) + HTML Format (navegadores/web) + CF_UNICODETEXT
        base_family, base_size = self._get_base_font_spec()
        ok_sys = copy_rich_segments_to_system_clipboard(
            segments,
            plain_text=plain_text,
            base_family=base_family,
            base_size=base_size,
        )
        if not ok_sys:
            try:
                self.tb.clipboard_clear()
                if plain_text:
                    self.tb.clipboard_append(plain_text)
            except Exception:
                pass

        EditorImageManager._RICH_CLIPBOARD = {
            "plain_text": plain_text,
            "only_image": False,
            "dib_hash": "",
            "segments": segments,
        }
        return True

    def _on_copy_event(self, _event=None):
        """Intercepta <<Copy>> (Ctrl+C) para copiar texto + imagens inline juntos."""
        try:
            sel = self.tb.tag_ranges("sel")
            if sel and len(sel) >= 2:
                self.copy_range(str(sel[0]), str(sel[1]))
        except Exception as e:
            logger.warning("Aviso ao copiar seleção: %s", e)
        return "break"

    def _on_cut_event(self, _event=None):
        """Intercepta <<Cut>> (Ctrl+X) para recortar texto + imagens inline com Undo/Redo."""
        try:
            if self.read_only or str(self.tb.cget("state")) == "disabled":
                return "break"
            sel = self.tb.tag_ranges("sel")
            if not sel or len(sel) < 2:
                return "break"
            s_idx, e_idx = str(sel[0]), str(sel[1])
            self.copy_range(s_idx, e_idx)

            commit_history_before_action(self.ctk_textbox)
            try:
                self.tb.edit_separator()
            except Exception:
                pass

            self.tb.delete(s_idx, e_idx)
            self._prune_dead_cards()

            try:
                self.tb.edit_separator()
            except Exception:
                pass
            record_history_after_action(self.ctk_textbox)
            self._notify_changed()
        except Exception as e:
            logger.warning("Aviso ao recortar seleção: %s", e)
        return "break"

    def _resolve_image_segment(self, seg: Dict[str, Any]) -> Optional[Dict[str, Any]]:
        """
        Resolve uma imagem copiada para o `ImageService` da nota de destino:
        - Reutiliza o arquivo deduplicado pelo SHA-256 quando presente;
        - Restaura automaticamente a partir dos bytes em memória caso a imagem original
          tenha sido recortada e salva/removida antes da colagem em outra nota.
        """
        rel = normalize_relative_image_path(seg.get("path"))
        display_name = (seg.get("name") or (os.path.basename(rel) if rel else "") or "imagem.png").strip()
        raw_bytes = seg.get("raw_bytes")
        fallback_ext = os.path.splitext(rel)[1] or ".png"

        if raw_bytes:
            try:
                meta = self.image_service.import_image_bytes(
                    raw_bytes,
                    original_name=display_name,
                    fallback_ext=fallback_ext,
                )
                meta["original_name"] = display_name or meta.get("original_name")
                return meta
            except Exception as e:
                logger.warning("Falha ao importar bytes da imagem colada %s: %s", display_name, e)

        if rel:
            local_abs = self.image_service.resolve_absolute_path(rel)
            if local_abs and os.path.isfile(local_abs):
                try:
                    meta = self.image_service.import_image_file(local_abs)
                    meta["original_name"] = display_name or meta.get("original_name")
                    return meta
                except Exception:
                    self.image_service.register_pending_path(rel)
                    return {
                        "relative_path": rel,
                        "abs_path": local_abs,
                        "original_name": display_name,
                    }

        src_abs = seg.get("abs_path")
        if src_abs and os.path.isfile(src_abs):
            try:
                meta = self.image_service.import_image_file(src_abs)
                meta["original_name"] = display_name or meta.get("original_name")
                return meta
            except Exception as e:
                logger.warning("Falha ao importar imagem copiada do caminho %s: %s", src_abs, e)

        return None

    def paste_rich_segments(self, segments: List[Dict[str, Any]]) -> bool:
        """
        Cola uma sequência ordenada de segmentos (texto com tags ricas + imagens inline)
        na posição do cursor, preservando posições exatas e registrando 1 único passo de Undo/Redo.
        """
        if self.read_only or not segments:
            return False
        try:
            if str(self.tb.cget("state")) == "disabled":
                return False
        except Exception:
            return False

        from utils.syntax_highlighter import auto_highlight_range

        commit_history_before_action(self.ctk_textbox)
        try:
            self.tb.edit_separator()
        except Exception:
            pass

        if self.tb.tag_ranges("sel"):
            self.tb.delete("sel.first", "sel.last")
            self._prune_dead_cards()

        paste_start = self.tb.index("insert")
        start_line = int(paste_start.split(".")[0])
        has_rich_tags = False
        pasted_any = False

        for idx_seg, seg in enumerate(segments):
            seg_type = seg.get("type")
            next_seg = segments[idx_seg + 1] if (idx_seg + 1) < len(segments) else None
            next_starts_with_nl = bool(
                next_seg
                and next_seg.get("type") == "text"
                and str(next_seg.get("text", "")).startswith("\n")
            )

            if seg_type == "text":
                txt = str(seg.get("text") or "")
                if not txt:
                    continue
                cur_pos = self.tb.index("insert")
                s_l, s_c = map(int, cur_pos.split("."))
                self.tb.insert(cur_pos, txt)
                nl_c = txt.count("\n")
                if nl_c == 0:
                    e_l = s_l
                    e_c = s_c + len(txt)
                else:
                    e_l = s_l + nl_c
                    e_c = len(txt) - txt.rfind("\n") - 1
                after_pos = f"{e_l}.{e_c}"
                self.tb.mark_set("insert", after_pos)

                tags = seg.get("tags") or ()
                for tag_name in tags:
                    try:
                        self.tb.tag_add(tag_name, cur_pos, after_pos)
                        has_rich_tags = True
                    except Exception:
                        pass
                pasted_any = True

            elif seg_type == "image":
                meta = self._resolve_image_segment(seg)
                if meta is None:
                    continue
                rel_path = normalize_relative_image_path(meta.get("relative_path") or meta.get("path"))
                if not rel_path:
                    continue
                abs_path = meta.get("abs_path") or self.image_service.resolve_absolute_path(rel_path)
                display_name = seg.get("name") or meta.get("original_name") or os.path.basename(rel_path)

                pos = self.tb.index("insert")
                line_num, col_num = map(int, pos.split("."))
                if col_num > 0:
                    self.tb.insert(pos, "\n")
                    pos = f"{line_num + 1}.0"

                card = InlineImageCard(
                    text_widget=self.tb,
                    relative_path=rel_path,
                    abs_path=abs_path,
                    display_name=display_name,
                    editable=not self.read_only,
                    on_delete=self.delete_card,
                    on_copy=self.copy_card,
                    max_width=self.max_width,
                    max_height=self.max_height,
                )
                self.tb.window_create(pos, window=card, padx=4, pady=6)
                self._cards[str(card)] = card
                self._session_added_paths.add(rel_path)
                self.image_service.register_pending_path(rel_path)

                img_idx = self.tb.index(card)
                after_idx = self.tb.index(f"{img_idx}+1c")

                if next_starts_with_nl:
                    self.tb.mark_set("insert", after_idx)
                else:
                    at_doc_end = self.tb.compare(after_idx, ">=", "end-1c")
                    next_char = "" if at_doc_end else self.tb.get(after_idx, f"{after_idx}+1c")
                    if next_char != "\n":
                        self.tb.insert(after_idx, "\n")
                    cursor_after = self.tb.index(f"{after_idx}+1c")
                    self.tb.mark_set("insert", cursor_after)
                pasted_any = True

        if not pasted_any:
            return False

        paste_end = self.tb.index("insert")
        end_line = int(paste_end.split(".")[0])
        try:
            self.tb.edit_separator()
        except Exception:
            pass

        rich_text = getattr(self.ctk_textbox, "_rich_text", None)
        if has_rich_tags and rich_text is not None:
            try:
                rich_text._recompute_composite_fonts(paste_start, paste_end)
            except Exception:
                pass
        if rich_text is not None and hasattr(rich_text, "on_after_paste"):
            try:
                rich_text.on_after_paste(renumber=True)
                paste_end = self.tb.index("insert")
            except Exception:
                pass

        try:
            auto_highlight_range(self.ctk_textbox, f"{start_line}.0", f"{end_line}.end")
        except Exception:
            pass

        record_history_after_action(self.ctk_textbox)
        try:
            self.tb.mark_set("insert", paste_end)
            self.tb.see(paste_end)
            self.tb.focus_set()
        except Exception:
            pass
        self._notify_changed()
        return True

    def try_paste_from_clipboard(self, clipboard_text: Optional[str] = None) -> bool:
        """
        Tenta colar conteúdo contendo imagens a partir do clipboard:
        1. Se houver texto no clipboard compatível com o último Ctrl+C/Ctrl+X rico do app,
           cola texto + formatação + imagens nas posições exatas e retorna True.
        2. Se houver texto diferente no clipboard, retorna False em O(1) para preservar
           a colagem de alta performance de textos puros.
        3. Se o clipboard de texto estiver vazio, verifica imagem (CF_DIB / PrintScreen),
           arquivos de imagem copiados do Explorer ou imagem copiada pelo botão do card.
        """
        if self.read_only:
            return False
        try:
            if str(self.tb.cget("state")) == "disabled":
                return False
        except Exception:
            return False

        if clipboard_text is None:
            try:
                clipboard_text = self.tb.clipboard_get()
            except tk.TclError:
                clipboard_text = ""

        if "\r" in clipboard_text:
            clipboard_text = clipboard_text.replace("\r\n", "\n").replace("\r", "\n")

        rich = EditorImageManager._RICH_CLIPBOARD

        # Caso 1: há texto no clipboard do sistema
        if clipboard_text != "":
            if (
                rich is not None
                and not rich.get("only_image")
                and rich.get("segments")
                and rich.get("plain_text") == clipboard_text
            ):
                if any(
                    seg.get("type") == "image" or bool(seg.get("tags"))
                    for seg in rich["segments"]
                ):
                    return self.paste_rich_segments(rich["segments"])
            elif rich is not None and not rich.get("only_image") and rich.get("plain_text") != clipboard_text:
                # Usuário copiou outro texto fora do aplicativo: descarta cache rico antigo
                EditorImageManager._RICH_CLIPBOARD = None

            # Verifica se há HTML Format vindo de outro app contendo imagens embutidas (data:image/...)
            if has_windows_clipboard_format(FORMAT_HTML):
                cf_html_raw = read_windows_clipboard_format(FORMAT_HTML)
                ext_segments = extract_segments_from_cf_html(cf_html_raw) if cf_html_raw else None
                if ext_segments:
                    return self.paste_rich_segments(ext_segments)
            return False

        # Caso 2: clipboard sem texto (imagem CF_DIB, arquivos do Explorer ou card copiado)
        clip = None
        try:
            from PIL import ImageGrab
            clip = ImageGrab.grabclipboard()
        except Exception:
            clip = None

        if isinstance(clip, Image.Image):
            if rich is not None and rich.get("only_image") and rich.get("segments"):
                saved_hash = rich.get("dib_hash") or ""
                if saved_hash and compute_pil_rgb_sha256(clip) == saved_hash:
                    return self.paste_rich_segments(rich["segments"])
                # Novo print / imagem externa diferente da copiada internamente
                EditorImageManager._RICH_CLIPBOARD = None
            try:
                meta = self.image_service.import_pil_image(clip)
                self.insert_stored_image(meta, record_history=True)
                return True
            except Exception as e:
                logger.warning("Falha ao colar imagem do clipboard: %s", e)
                return False

        if isinstance(clip, list):
            img_files = [
                p for p in clip
                if isinstance(p, str)
                and os.path.isfile(p)
                and os.path.splitext(p)[1].lower() in SUPPORTED_IMAGE_EXTENSIONS
            ]
            if not img_files:
                return False
            inserted_any = False
            for fpath in img_files:
                try:
                    self.insert_image_from_file(fpath)
                    inserted_any = True
                except Exception as e:
                    logger.warning("Falha ao colar arquivo de imagem %s: %s", fpath, e)
            return inserted_any

        if rich is not None and rich.get("only_image") and rich.get("segments"):
            return self.paste_rich_segments(rich["segments"])

        # Fallback: se o app de origem gravou CF_HTML com imagens mas tk.clipboard_get() retornou vazio
        if has_windows_clipboard_format(FORMAT_HTML):
            cf_html_raw = read_windows_clipboard_format(FORMAT_HTML)
            ext_segments = extract_segments_from_cf_html(cf_html_raw) if cf_html_raw else None
            if ext_segments:
                return self.paste_rich_segments(ext_segments)

        return False

    def try_paste_image_from_clipboard(self) -> bool:
        """Compatibilidade: tenta colar imagem pura ou arquivos de imagem do clipboard."""
        return self.try_paste_from_clipboard(clipboard_text="")

    def insert_stored_image(
        self,
        meta: Dict[str, Any],
        at_index: Optional[str] = None,
        record_history: bool = True,
    ) -> Optional[InlineImageCard]:
        """Insere um card de imagem já armazenado no `ImageService` na posição do editor."""
        if self.read_only and record_history:
            return None

        rel_path = normalize_relative_image_path(meta.get("relative_path") or meta.get("path"))
        if not rel_path:
            return None
        abs_path = meta.get("abs_path") or self.image_service.resolve_absolute_path(rel_path)
        display_name = meta.get("original_name") or meta.get("name") or os.path.basename(rel_path)

        if record_history:
            commit_history_before_action(self.ctk_textbox)

        # Remove seleção se o usuário estiver substituindo texto
        if at_index is None and self.tb.tag_ranges("sel"):
            self.tb.delete("sel.first", "sel.last")

        pos = self.tb.index(at_index or "insert")
        line_str, col_str = pos.split(".")
        line_num, col_num = int(line_str), int(col_str)

        # Mantém a imagem em linha própria limpa para não deslocar índices de sintaxe/ortografia
        if at_index is None:
            if col_num > 0:
                self.tb.insert(pos, "\n")
                pos = f"{line_num + 1}.0"
            elif self.tb.get(f"{line_num}.0", f"{line_num}.end"):
                # Há texto após o cursor na mesma linha: joga o texto para a linha abaixo
                self.tb.insert(pos, "\n")
                pos = f"{line_num}.0"

        card = InlineImageCard(
            text_widget=self.tb,
            relative_path=rel_path,
            abs_path=abs_path,
            display_name=display_name,
            editable=not self.read_only,
            on_delete=self.delete_card,
            on_copy=self.copy_card,
            max_width=self.max_width,
            max_height=self.max_height,
        )
        self.tb.window_create(pos, window=card, padx=4, pady=6)
        self._cards[str(card)] = card
        self._session_added_paths.add(rel_path)
        self.image_service.register_pending_path(rel_path)

        if at_index is None:
            # Garante uma nova linha após o card para continuar digitando naturalmente abaixo
            img_idx = self.tb.index(card)
            after_idx = self.tb.index(f"{img_idx}+1c")
            at_doc_end = self.tb.compare(after_idx, ">=", "end-1c")
            next_char = "" if at_doc_end else self.tb.get(after_idx, f"{after_idx}+1c")
            if next_char != "\n":
                self.tb.insert(after_idx, "\n")
            cursor_after = self.tb.index(f"{after_idx}+1c")
            self.tb.mark_set("insert", cursor_after)
            self.tb.see(cursor_after)
            self.tb.focus_set()

        if record_history:
            record_history_after_action(self.ctk_textbox)
            self._notify_changed()

        return card

    def delete_card(self, card: InlineImageCard) -> bool:
        """Remove a imagem do editor durante a edição (com suporte total a Ctrl+Z)."""
        if self.read_only:
            return False
        key = str(card)
        if not card.winfo_exists():
            self._cards.pop(key, None)
            return False

        commit_history_before_action(self.ctk_textbox)
        try:
            idx = self.tb.index(card)
            line_num = int(idx.split(".")[0])
            line_text = self.tb.get(f"{line_num}.0", f"{line_num}.end")
            # Remove a janela e, se a linha continha apenas a imagem + quebra, limpa a linha vazia
            next_idx = self.tb.index(f"{idx}+1c")
            if line_text == "" and self.tb.get(next_idx, f"{next_idx}+1c") == "\n":
                self.tb.delete(idx, f"{next_idx}+1c")
            else:
                self.tb.delete(idx)
        except Exception as e:
            logger.warning("Erro ao remover imagem do editor: %s", e)
            return False

        self._cards.pop(key, None)
        record_history_after_action(self.ctk_textbox)
        self._notify_changed()
        try:
            self.tb.focus_set()
        except Exception:
            pass
        return True

    # ==========================================================================
    # Serialização e restauração (usadas pelo RichTextController e Undo/Redo)
    # ==========================================================================

    def serialize_images(self) -> List[Dict[str, str]]:
        """Retorna todas as imagens atualmente no editor ordenadas pela posição (linha.coluna)."""
        self._prune_dead_cards()
        items: List[Tuple[Tuple[int, int], Dict[str, str]]] = []
        try:
            win_names = self.tb.window_names()
        except Exception:
            win_names = ()

        for w_name in win_names:
            card = self._cards.get(str(w_name))
            if card is None or not card.winfo_exists():
                continue
            try:
                idx = str(self.tb.index(w_name))
                dot = idx.find(".")
                pos_key = (int(idx[:dot]), int(idx[dot + 1:])) if dot != -1 else (1, 0)
            except Exception:
                continue
            items.append(
                (
                    pos_key,
                    {
                        "path": card.relative_path,
                        "index": idx,
                        "name": card.display_name,
                    },
                )
            )

        items.sort(key=lambda pair: pair[0])
        return [spec for _, spec in items]

    def get_image_count(self) -> int:
        return len(self.serialize_images())

    def get_cards(self) -> List[InlineImageCard]:
        self._prune_dead_cards()
        ordered: List[Tuple[Tuple[int, int], InlineImageCard]] = []
        for w_name in self.tb.window_names():
            card = self._cards.get(str(w_name))
            if card is not None and card.winfo_exists():
                try:
                    idx = str(self.tb.index(w_name))
                    l_s, c_s = idx.split(".")
                    ordered.append(((int(l_s), int(c_s)), card))
                except Exception:
                    pass
        ordered.sort(key=lambda x: x[0])
        return [c for _, c in ordered]

    def load_images(self, specs: List[Dict[str, Any]]):
        """Recria todos os cards inline a partir da lista serializada no `formatting_json`."""
        self.clear(release_pending=False)
        if not specs:
            return

        was_disabled = str(self.tb.cget("state")) == "disabled"
        if was_disabled:
            self.tb.configure(state="normal")
        try:
            # Ordena em ordem crescente de posição
            parsed: List[Tuple[Tuple[int, int], Dict[str, Any]]] = []
            for item in specs:
                if not isinstance(item, dict):
                    continue
                rel = normalize_relative_image_path(item.get("path"))
                if not rel:
                    continue
                raw_idx = str(item.get("index") or "1.0")
                try:
                    l_s, c_s = raw_idx.split(".")
                    pos_key = (max(1, int(l_s)), max(0, int(c_s)))
                except Exception:
                    pos_key = (1, 0)
                parsed.append(
                    (
                        pos_key,
                        {
                            "path": rel,
                            "index": f"{pos_key[0]}.{pos_key[1]}",
                            "name": str(item.get("name") or os.path.basename(rel)),
                        },
                    )
                )

            parsed.sort(key=lambda pair: pair[0])

            for (target_line, target_col), spec in parsed:
                # Garante que a linha de destino exista no documento
                end_line = int(str(self.tb.index("end-1c")).split(".")[0])
                if target_line > end_line:
                    self.tb.insert("end-1c", "\n" * (target_line - end_line))

                target_idx = f"{target_line}.{target_col}"
                abs_path = self.image_service.resolve_absolute_path(spec["path"])
                card = InlineImageCard(
                    text_widget=self.tb,
                    relative_path=spec["path"],
                    abs_path=abs_path,
                    display_name=spec["name"],
                    editable=not self.read_only,
                    on_delete=self.delete_card,
                    on_copy=self.copy_card,
                    max_width=self.max_width,
                    max_height=self.max_height,
                )
                self.tb.window_create(target_idx, window=card, padx=4, pady=6)
                self._cards[str(card)] = card
        finally:
            if was_disabled:
                self.tb.configure(state="disabled")
