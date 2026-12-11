"""
Gerenciador Central de Temas, Paletas de Cores, Fontes e Avatar de Perfil
para o Diário de Anotações Inteligente.

Responsabilidades:
- Definir os 11 temas oficiais (Claro, Escuro, Azul, Roxo, Lilás, Rosa, Vermelho,
  Amarelo, Laranja, Verde e Personalizado) com harmonia e contraste acessíveis.
- Validar e manipular cores hexadecimais (#RRGGBB), calculando contraste de texto,
  hover, cores secundárias e modo base Claro/Escuro automaticamente.
- Listar fontes instaladas no Windows de forma segura.
- Gerar avatares circulares (foto do usuário em JPG/JPEG/PNG ou avatar padrão com iniciais).
- Aplicar as configurações visuais globalmente em `config.COLORS`, `ctk.set_appearance_mode`
  e nos componentes Tkinter/CustomTkinter do aplicativo.
"""

import logging
import os
import re
import tkinter as tk
import tkinter.font as tkfont
from typing import Any, Dict, List, Optional, Tuple

import customtkinter as ctk
from PIL import Image, ImageDraw, ImageFont, ImageOps

import config

logger = logging.getLogger(__name__)

HEX_COLOR_RE = re.compile(r"^#[0-9A-Fa-f]{6}$")
ALLOWED_PROFILE_PHOTO_EXTENSIONS = (".jpg", ".jpeg", ".png")

# Catálogo completo dos 11 temas disponíveis (ordem exibida na tela de Configurações)
THEME_PRESETS: Dict[str, Dict[str, str]] = {
    "claro": {
        "label": "Claro (padrão)",
        "cor_fundo": "#F8FAFC",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#F1F5F9",
        "cor_botao": "#E2E8F0",
        "cor_texto": "#0F172A",
        "cor_destaque": "#2563EB",
        "cor_borda": "#CBD5E1",
    },
    "escuro": {
        "label": "Escuro",
        "cor_fundo": "#0B1120",
        "cor_painel": "#1E293B",
        "cor_menu": "#0F172A",
        "cor_botao": "#334155",
        "cor_texto": "#F8FAFC",
        "cor_destaque": "#3B82F6",
        "cor_borda": "#334155",
    },
    "azul": {
        "label": "Azul",
        "cor_fundo": "#EFF6FF",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#DBEAFE",
        "cor_botao": "#BFDBFE",
        "cor_texto": "#0F172A",
        "cor_destaque": "#1D4ED8",
        "cor_borda": "#93C5FD",
    },
    "roxo": {
        "label": "Roxo",
        "cor_fundo": "#F5F3FF",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#EDE9FE",
        "cor_botao": "#DDD6FE",
        "cor_texto": "#1E1B4B",
        "cor_destaque": "#7C3AED",
        "cor_borda": "#C4B5FD",
    },
    "lilas": {
        "label": "Lilás",
        "cor_fundo": "#FAF5FF",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#F3E8FF",
        "cor_botao": "#E9D5FF",
        "cor_texto": "#3B0764",
        "cor_destaque": "#A855F7",
        "cor_borda": "#D8B4FE",
    },
    "rosa": {
        "label": "Rosa",
        "cor_fundo": "#FDF2F8",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#FCE7F3",
        "cor_botao": "#FBCFE8",
        "cor_texto": "#500724",
        "cor_destaque": "#DB2777",
        "cor_borda": "#F9A8D4",
    },
    "vermelho": {
        "label": "Vermelho",
        "cor_fundo": "#FEF2F2",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#FEE2E2",
        "cor_botao": "#FECACA",
        "cor_texto": "#450A0A",
        "cor_destaque": "#DC2626",
        "cor_borda": "#FCA5A5",
    },
    "amarelo": {
        "label": "Amarelo",
        "cor_fundo": "#FEFCE8",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#FEF9C3",
        "cor_botao": "#FEF08A",
        "cor_texto": "#422006",
        "cor_destaque": "#CA8A04",
        "cor_borda": "#FACC15",
    },
    "laranja": {
        "label": "Laranja",
        "cor_fundo": "#FFF7ED",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#FFEDD5",
        "cor_botao": "#FED7AA",
        "cor_texto": "#431407",
        "cor_destaque": "#EA580C",
        "cor_borda": "#FDBA74",
    },
    "verde": {
        "label": "Verde",
        "cor_fundo": "#F0FDF4",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#DCFCE7",
        "cor_botao": "#BBF7D0",
        "cor_texto": "#052E16",
        "cor_destaque": "#16A34A",
        "cor_borda": "#86EFAC",
    },
    "personalizado": {
        "label": "Personalizado",
        "cor_fundo": "#F8FAFC",
        "cor_painel": "#FFFFFF",
        "cor_menu": "#F1F5F9",
        "cor_botao": "#E2E8F0",
        "cor_texto": "#0F172A",
        "cor_destaque": "#2563EB",
        "cor_borda": "#CBD5E1",
    },
}

THEME_KEYS_ORDER: Tuple[str, ...] = tuple(THEME_PRESETS.keys())

# Mapeamento reverso Rótulo -> Chave para ComboBoxes
THEME_LABEL_TO_KEY: Dict[str, str] = {
    meta["label"]: key for key, meta in THEME_PRESETS.items()
}

DEFAULT_FONT_FAMILIES_FALLBACK: List[str] = [
    "Segoe UI",
    "Arial",
    "Calibri",
    "Verdana",
    "Tahoma",
    "Trebuchet MS",
    "Consolas",
    "Courier New",
    "Georgia",
    "Times New Roman",
    "Cambria",
    "Candara",
    "Franklin Gothic Medium",
    "Lucida Sans Unicode",
]

# Padrão oficial de visualização (usado em "Restaurar padrão")
DEFAULT_VISUAL_SETTINGS: Dict[str, Any] = {
    "tema": "claro",
    "cor_fundo": THEME_PRESETS["claro"]["cor_fundo"],
    "cor_painel": THEME_PRESETS["claro"]["cor_painel"],
    "cor_menu": THEME_PRESETS["claro"]["cor_menu"],
    "cor_botao": THEME_PRESETS["claro"]["cor_botao"],
    "cor_texto": THEME_PRESETS["claro"]["cor_texto"],
    "cor_destaque": THEME_PRESETS["claro"]["cor_destaque"],
    "cor_borda": THEME_PRESETS["claro"]["cor_borda"],
    "fonte_geral": "Segoe UI",
    "tamanho_fonte": 13,
    "estilo_fonte_geral": "normal",
    "fonte_anotacao": "Segoe UI",
    "tamanho_fonte_anotacao": 15,
    "estilo_fonte_anotacao": "normal",
    "tamanho_fonte_menu": 13,
    "foto_perfil": "",
}

# Estado visual ativo na sessão atual
ACTIVE_VISUAL_SETTINGS: Dict[str, Any] = dict(DEFAULT_VISUAL_SETTINGS)

# Snapshot imutável dos tokens originais de config.COLORS para restauração de semânticos
_BASE_SEMANTIC_COLORS: Dict[str, Any] = {
    "secondary": ("#7C3AED", "#8B5CF6"),
    "secondary_hover": ("#6D28D9", "#7C3AED"),
    "accent": ("#4F46E5", "#6366F1"),
    "accent_hover": ("#4338CA", "#4F46E5"),
    "success": ("#059669", "#10B981"),
    "success_hover": ("#047857", "#059669"),
    "warning": ("#D97706", "#F59E0B"),
    "warning_hover": ("#B45309", "#D97706"),
    "danger": ("#DC2626", "#EF4444"),
    "danger_hover": ("#B91C1C", "#DC2626"),
}

_SYSTEM_FONTS_CACHE: Optional[List[str]] = None


# ==============================================================================
# Utilitários de cor e contraste
# ==============================================================================


def is_valid_hex_color(value: Any) -> bool:
    return isinstance(value, str) and bool(HEX_COLOR_RE.match(value.strip()))


def normalize_hex_color(value: Any, fallback: str = "#FFFFFF") -> str:
    if isinstance(value, str):
        candidate = value.strip()
        if not candidate.startswith("#") and len(candidate) == 6:
            candidate = "#" + candidate
        if HEX_COLOR_RE.match(candidate):
            return candidate.upper()
    return fallback.upper()


def _hex_to_rgb(hex_color: str) -> Tuple[int, int, int]:
    h = normalize_hex_color(hex_color, "#FFFFFF").lstrip("#")
    return int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16)


def _rgb_to_hex(r: int, g: int, b: int) -> str:
    return "#{:02X}{:02X}{:02X}".format(
        max(0, min(255, int(round(r)))),
        max(0, min(255, int(round(g)))),
        max(0, min(255, int(round(b)))),
    )


def is_dark_color(hex_color: str) -> bool:
    """Retorna True se a cor possuir luminância percebida escura."""
    r, g, b = _hex_to_rgb(hex_color)
    luminance = 0.299 * r + 0.587 * g + 0.114 * b
    return luminance < 140.0


def contrast_text_color(bg_hex: str) -> str:
    """Retorna branco ou grafite escuro para garantir alto contraste sobre `bg_hex`."""
    return "#FFFFFF" if is_dark_color(bg_hex) else "#0F172A"


def shift_color(hex_color: str, factor: float) -> str:
    """
    Clareia (factor > 0) ou escurece (factor < 0) uma cor hexadecimal.
    Ex.: factor=-0.15 escurece 15%; factor=+0.15 clareia 15%.
    """
    r, g, b = _hex_to_rgb(hex_color)
    if factor >= 0:
        r = r + (255 - r) * factor
        g = g + (255 - g) * factor
        b = b + (255 - b) * factor
    else:
        scale = max(0.0, 1.0 + factor)
        r *= scale
        g *= scale
        b *= scale
    return _rgb_to_hex(r, g, b)


def blend_colors(hex_a: str, hex_b: str, weight_a: float = 0.5) -> str:
    """Mistura duas cores hexadecimais com peso `weight_a` (0.0 a 1.0)."""
    w = max(0.0, min(1.0, float(weight_a)))
    ra, ga, ba = _hex_to_rgb(hex_a)
    rb, gb, bb = _hex_to_rgb(hex_b)
    return _rgb_to_hex(
        ra * w + rb * (1.0 - w),
        ga * w + gb * (1.0 - w),
        ba * w + bb * (1.0 - w),
    )


def get_theme_preset(theme_key: str) -> Dict[str, str]:
    key = normalize_theme_key(theme_key)
    return dict(THEME_PRESETS.get(key, THEME_PRESETS["claro"]))


def normalize_theme_key(theme_name: Any) -> str:
    """Normaliza chaves de tema (aceita 'light'/'dark' legados ou rótulos em português)."""
    if not isinstance(theme_name, str):
        return "claro"
    raw = theme_name.strip().lower()
    legacy_map = {
        "light": "claro",
        "claro (padrão)": "claro",
        "claro (padrao)": "claro",
        "dark": "escuro",
        "lilás": "lilas",
    }
    if raw in legacy_map:
        return legacy_map[raw]
    if raw in THEME_PRESETS:
        return raw
    for key, meta in THEME_PRESETS.items():
        if meta["label"].lower() == raw:
            return key
    return "claro"


def sanitize_visual_settings(raw: Optional[Dict[str, Any]]) -> Dict[str, Any]:
    """
    Normaliza e valida um dicionário de configurações visuais, preenchendo eventuais
    campos ausentes ou inválidos com valores seguros do tema selecionado.
    """
    data = dict(raw or {})
    tema = normalize_theme_key(data.get("tema", DEFAULT_VISUAL_SETTINGS["tema"]))
    preset = get_theme_preset(tema)

    cor_fundo = normalize_hex_color(data.get("cor_fundo"), preset["cor_fundo"])
    cor_painel = normalize_hex_color(data.get("cor_painel"), preset["cor_painel"])
    cor_menu = normalize_hex_color(data.get("cor_menu"), preset["cor_menu"])
    cor_botao = normalize_hex_color(data.get("cor_botao"), preset["cor_botao"])
    cor_texto = normalize_hex_color(data.get("cor_texto"), preset["cor_texto"])
    cor_destaque = normalize_hex_color(data.get("cor_destaque"), preset["cor_destaque"])
    cor_borda = normalize_hex_color(data.get("cor_borda"), preset["cor_borda"])

    fonte_geral = str(data.get("fonte_geral") or "Segoe UI").strip() or "Segoe UI"
    fonte_anotacao = str(data.get("fonte_anotacao") or "Segoe UI").strip() or "Segoe UI"

    def _clamp_int(val: Any, default: int, lo: int, hi: int) -> int:
        try:
            return max(lo, min(hi, int(val)))
        except Exception:
            return default

    tamanho_fonte = _clamp_int(data.get("tamanho_fonte"), 13, 9, 22)
    tamanho_fonte_anotacao = _clamp_int(data.get("tamanho_fonte_anotacao"), 15, 10, 32)
    tamanho_fonte_menu = _clamp_int(data.get("tamanho_fonte_menu"), 13, 10, 20)

    estilo_geral = str(data.get("estilo_fonte_geral") or "normal").strip().lower()
    if estilo_geral not in ("normal", "bold"):
        estilo_geral = "normal"

    estilo_anot = str(data.get("estilo_fonte_anotacao") or "normal").strip().lower()
    if estilo_anot not in ("normal", "bold"):
        estilo_anot = "normal"

    foto_perfil = str(data.get("foto_perfil") or "").strip()

    return {
        "tema": tema,
        "cor_fundo": cor_fundo,
        "cor_painel": cor_painel,
        "cor_menu": cor_menu,
        "cor_botao": cor_botao,
        "cor_texto": cor_texto,
        "cor_destaque": cor_destaque,
        "cor_borda": cor_borda,
        "fonte_geral": fonte_geral,
        "tamanho_fonte": tamanho_fonte,
        "estilo_fonte_geral": estilo_geral,
        "fonte_anotacao": fonte_anotacao,
        "tamanho_fonte_anotacao": tamanho_fonte_anotacao,
        "estilo_fonte_anotacao": estilo_anot,
        "tamanho_fonte_menu": tamanho_fonte_menu,
        "foto_perfil": foto_perfil,
    }


def resolve_appearance_mode(settings: Dict[str, Any]) -> str:
    """Determina o modo base ('dark' ou 'light') do CustomTkinter conforme a cor de fundo."""
    clean = sanitize_visual_settings(settings)
    return "dark" if is_dark_color(clean["cor_fundo"]) else "light"


def build_palette_dict(settings: Dict[str, Any]) -> Dict[str, Any]:
    """
    Constrói o dicionário completo de tokens compatível com `config.COLORS` a partir
    das cores personalizadas do tema selecionado.
    """
    clean = sanitize_visual_settings(settings)
    bg = clean["cor_fundo"]
    panel = clean["cor_painel"]
    menu = clean["cor_menu"]
    button = clean["cor_botao"]
    text = clean["cor_texto"]
    accent = clean["cor_destaque"]
    border = clean["cor_borda"]

    accent_hover = shift_color(accent, -0.15 if not is_dark_color(accent) else -0.18)
    muted_text = blend_colors(text, panel, weight_a=0.58)
    button_text = contrast_text_color(button)

    palette: Dict[str, Any] = dict(_BASE_SEMANTIC_COLORS)
    palette.update(
        {
            "primary": (accent, accent),
            "primary_hover": (accent_hover, accent_hover),
            "bg_dark": (bg, bg),
            "sidebar": (menu, menu),
            "card_dark": (panel, panel),
            "card_dark_alt": (button, button),
            "text_dark": (text, text),
            "text_muted": (muted_text, muted_text),
            "border_dark": (border, border),
            "button_text": (button_text, button_text),
            # Aliases retrocompatíveis
            "bg_light": bg,
            "card_light": panel,
            "card_light_alt": button,
            "text_light": text,
            "border_light": border,
        }
    )
    return palette


def apply_visual_settings_globally(
    settings: Optional[Dict[str, Any]],
    apply_ctk_mode: bool = True,
) -> Dict[str, Any]:
    """
    Atualiza globalmente `config.COLORS`, `ACTIVE_VISUAL_SETTINGS`, o modo de aparência
    do CustomTkinter e a lista de fontes disponíveis do editor.
    """
    clean = sanitize_visual_settings(settings)
    ACTIVE_VISUAL_SETTINGS.clear()
    ACTIVE_VISUAL_SETTINGS.update(clean)

    # Atualiza config.COLORS in-place mantendo a referência do objeto em todo o projeto
    palette = build_palette_dict(clean)
    config.COLORS.update(palette)

    if apply_ctk_mode:
        try:
            mode = resolve_appearance_mode(clean)
            ctk.set_appearance_mode(mode)
        except Exception as e:
            logger.warning("Aviso ao definir modo de aparência do CustomTkinter: %s", e)

    # Garante que as fontes escolhidas estejam disponíveis nos combos do editor rico
    try:
        from utils import rich_text as rt_mod

        for fam in (clean["fonte_geral"], clean["fonte_anotacao"]):
            if fam and fam not in rt_mod.AVAILABLE_FONTS:
                rt_mod.AVAILABLE_FONTS.append(fam)
    except Exception:
        pass

    return dict(clean)


def get_active_visual_settings() -> Dict[str, Any]:
    return dict(ACTIVE_VISUAL_SETTINGS)


def get_ui_font(
    size_delta: int = 0,
    weight: Optional[str] = None,
    size_override: Optional[int] = None,
) -> ctk.CTkFont:
    """Cria CTkFont baseada na fonte geral configurada pelo usuário."""
    cfg = ACTIVE_VISUAL_SETTINGS
    fam = cfg.get("fonte_geral", "Segoe UI")
    base_sz = int(cfg.get("tamanho_fonte", 13))
    sz = int(size_override) if size_override is not None else max(9, base_sz + int(size_delta))
    wt = weight if weight in ("normal", "bold") else cfg.get("estilo_fonte_geral", "normal")
    return ctk.CTkFont(family=fam, size=sz, weight=wt)


def get_menu_font(weight: Optional[str] = None, size_delta: int = 0) -> ctk.CTkFont:
    """Cria CTkFont baseada na fonte geral e tamanho configurado para menus e botões."""
    cfg = ACTIVE_VISUAL_SETTINGS
    fam = cfg.get("fonte_geral", "Segoe UI")
    menu_sz = max(9, int(cfg.get("tamanho_fonte_menu", 13)) + int(size_delta))
    wt = weight if weight in ("normal", "bold") else (
        "bold" if cfg.get("estilo_fonte_geral") == "bold" else "bold"
    )
    return ctk.CTkFont(family=fam, size=menu_sz, weight=wt)


def get_note_font_defaults() -> Tuple[str, int, str]:
    """Retorna `(fonte_anotacao, tamanho_fonte_anotacao, estilo_fonte_anotacao)` ativos."""
    cfg = ACTIVE_VISUAL_SETTINGS
    return (
        str(cfg.get("fonte_anotacao", "Segoe UI")),
        int(cfg.get("tamanho_fonte_anotacao", 15)),
        str(cfg.get("estilo_fonte_anotacao", "normal")),
    )


def apply_theme_to_textbox(
    ctk_textbox: ctk.CTkTextbox,
    settings: Optional[Dict[str, Any]] = None,
) -> None:
    """
    Aplica cores de painel, texto, cursor e destaque/seleção em um CTkTextbox / tk.Text,
    preservando integralmente conteúdo e formatações ricas.
    """
    clean = sanitize_visual_settings(settings or ACTIVE_VISUAL_SETTINGS)
    try:
        ctk_textbox.configure(
            fg_color=config.COLORS["card_dark"],
            text_color=config.COLORS["text_dark"],
            border_color=config.COLORS["border_dark"],
        )
    except Exception:
        pass

    try:
        tb = ctk_textbox._textbox
        sel_bg = clean["cor_destaque"]
        sel_fg = contrast_text_color(sel_bg)
        tb.configure(
            selectbackground=sel_bg,
            selectforeground=sel_fg,
            inactiveselectbackground=blend_colors(sel_bg, clean["cor_painel"], 0.45),
            insertbackground=clean["cor_texto"],
        )
    except Exception:
        pass


# ==============================================================================
# Fontes instaladas no sistema (Windows)
# ==============================================================================


def get_system_font_families(root: Optional[tk.Misc] = None) -> List[str]:
    """
    Retorna a lista ordenada de famílias de fontes instaladas no computador (Windows),
    filtrando fontes verticais iniciadas por '@' e garantindo as fontes essenciais no topo.
    """
    global _SYSTEM_FONTS_CACHE
    if _SYSTEM_FONTS_CACHE is not None:
        return list(_SYSTEM_FONTS_CACHE)

    discovered: List[str] = []
    try:
        raw_families = tkfont.families(root=root) if root is not None else tkfont.families()
        seen = set()
        for fam in raw_families:
            name = str(fam).strip()
            if not name or name.startswith("@"):
                continue
            low = name.lower()
            if low not in seen:
                seen.add(low)
                discovered.append(name)
    except Exception:
        discovered = []

    if not discovered:
        return list(DEFAULT_FONT_FAMILIES_FALLBACK)

    # Prioriza fontes muito utilizadas no Windows no topo, seguidas do restante em ordem alfabética
    preferred_lower = {f.lower(): idx for idx, f in enumerate(DEFAULT_FONT_FAMILIES_FALLBACK)}
    preferred_present = sorted(
        [f for f in discovered if f.lower() in preferred_lower],
        key=lambda f: preferred_lower[f.lower()],
    )
    others = sorted(
        [f for f in discovered if f.lower() not in preferred_lower],
        key=lambda f: f.lower(),
    )
    _SYSTEM_FONTS_CACHE = preferred_present + others
    return list(_SYSTEM_FONTS_CACHE)


# ==============================================================================
# Validação e renderização de Foto de Perfil (Avatar Circular com Fallback Seguro)
# ==============================================================================


def validate_profile_photo_path(file_path: str) -> Tuple[bool, str]:
    """
    Valida se o arquivo selecionado existe, possui extensão JPG/JPEG/PNG e é uma
    imagem íntegra legível pelo Pillow.
    """
    path = (file_path or "").strip()
    if not path:
        return True, ""
    if not os.path.isfile(path):
        return False, "O arquivo de imagem selecionado não foi encontrado no computador."
    ext = os.path.splitext(path)[1].lower()
    if ext not in ALLOWED_PROFILE_PHOTO_EXTENSIONS:
        return False, "Formato não suportado. Selecione uma imagem JPG, JPEG ou PNG."
    try:
        with Image.open(path) as img:
            img.verify()
    except Exception:
        return False, "Não foi possível carregar a imagem selecionada. Verifique se o arquivo está íntegro."
    return True, ""


def _extract_initials(full_name: str) -> str:
    parts = [p for p in str(full_name or "").strip().split() if p]
    if not parts:
        return "U"
    if len(parts) == 1:
        return parts[0][:2].upper()
    return (parts[0][0] + parts[-1][0]).upper()


def _create_default_avatar_pil(full_name: str, size: int, accent_hex: str) -> Image.Image:
    """Gera avatar circular padrão com as iniciais do usuário sobre a cor de destaque."""
    scale = 4
    big = max(32, int(size) * scale)
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)

    bg_rgb = _hex_to_rgb(accent_hex)
    border_rgb = _hex_to_rgb(shift_color(accent_hex, 0.25))
    text_rgb = _hex_to_rgb(contrast_text_color(accent_hex))

    margin = max(2, scale)
    draw.ellipse(
        (margin, margin, big - margin - 1, big - margin - 1),
        fill=(*bg_rgb, 255),
        outline=(*border_rgb, 255),
        width=max(2, scale),
    )

    initials = _extract_initials(full_name)
    font_size = int(big * 0.38)
    font_obj = None
    for candidate in ("segoeuib.ttf", "arialbd.ttf", "calibrib.ttf", "segoeui.ttf", "arial.ttf"):
        try:
            font_obj = ImageFont.truetype(candidate, font_size)
            break
        except Exception:
            continue
    if font_obj is None:
        font_obj = ImageFont.load_default()

    bbox = draw.textbbox((0, 0), initials, font=font_obj)
    tw = bbox[2] - bbox[0]
    th = bbox[3] - bbox[1]
    tx = (big - tw) / 2.0 - bbox[0]
    ty = (big - th) / 2.0 - bbox[1]
    draw.text((tx, ty), initials, fill=(*text_rgb, 255), font=font_obj)

    return img.resize((size, size), Image.Resampling.LANCZOS)


def create_profile_avatar_pil(
    photo_path: str,
    full_name: str = "",
    size: int = 44,
    accent_hex: Optional[str] = None,
) -> Tuple[Image.Image, bool]:
    """
    Carrega e recorta em círculo a imagem de perfil do usuário (ou gera avatar padrão).
    Retorna `(pil_image_rgba, loaded_from_photo)`.
    Nunca lança exceção se o arquivo estiver ausente ou corrompido.
    """
    accent = normalize_hex_color(
        accent_hex or ACTIVE_VISUAL_SETTINGS.get("cor_destaque", "#2563EB"),
        "#2563EB",
    )
    size = max(24, int(size))
    path = (photo_path or "").strip()

    if path and os.path.isfile(path):
        ext = os.path.splitext(path)[1].lower()
        if ext in ALLOWED_PROFILE_PHOTO_EXTENSIONS:
            try:
                scale = 4
                big = size * scale
                with Image.open(path) as src:
                    src_rgba = ImageOps.exif_transpose(src).convert("RGBA")
                    fitted = ImageOps.fit(
                        src_rgba,
                        (big, big),
                        method=Image.Resampling.LANCZOS,
                        centering=(0.5, 0.5),
                    )
                mask = Image.new("L", (big, big), 0)
                mdraw = ImageDraw.Draw(mask)
                margin = max(2, scale)
                mdraw.ellipse((margin, margin, big - margin - 1, big - margin - 1), fill=255)

                out = Image.new("RGBA", (big, big), (0, 0, 0, 0))
                out.paste(fitted, (0, 0), mask)

                # Borda sutil ao redor da foto circular
                border_draw = ImageDraw.Draw(out)
                border_rgb = _hex_to_rgb(accent)
                border_draw.ellipse(
                    (margin, margin, big - margin - 1, big - margin - 1),
                    outline=(*border_rgb, 220),
                    width=max(2, scale),
                )
                return out.resize((size, size), Image.Resampling.LANCZOS), True
            except Exception as e:
                logger.warning("Falha ao carregar foto de perfil '%s': %s", path, e)

    return _create_default_avatar_pil(full_name, size, accent), False


def load_profile_avatar_ctk_image(
    photo_path: str,
    full_name: str = "",
    size: int = 44,
    accent_hex: Optional[str] = None,
) -> Tuple[ctk.CTkImage, bool]:
    """Retorna `(CTkImage, loaded_from_photo)` pronto para exibição no CustomTkinter."""
    pil_img, from_photo = create_profile_avatar_pil(
        photo_path=photo_path,
        full_name=full_name,
        size=size,
        accent_hex=accent_hex,
    )
    ctk_img = ctk.CTkImage(light_image=pil_img, dark_image=pil_img, size=(size, size))
    return ctk_img, from_photo


def apply_global_fonts_to_tree(
    root_widget: tk.Misc,
    settings: Optional[Dict[str, Any]] = None,
) -> None:
    """
    Percorre recursivamente uma árvore de widgets CustomTkinter aplicando:
    - Família, tamanho (com escala proporcional a partir do padrão 13) e estilo (normal/negrito)
      da fonte geral em rótulos, entradas, checkboxes, switches e combos.
    - Família e tamanho dos menus/botões em `CTkButton`.
    - Cores de painel, texto, cursor e destaque/seleção em `CTkTextbox`.

    Ignora subárvores marcadas com `_skip_global_font = True` (ex.: painel de pré-visualização).
    """
    clean = sanitize_visual_settings(settings or ACTIVE_VISUAL_SETTINGS)
    ui_fam = clean["fonte_geral"]
    ui_delta = int(clean["tamanho_fonte"]) - 13
    menu_delta = int(clean["tamanho_fonte_menu"]) - 13
    ui_bold = (clean["estilo_fonte_geral"] == "bold")

    font_widgets = (
        ctk.CTkLabel,
        ctk.CTkButton,
        ctk.CTkEntry,
        ctk.CTkComboBox,
        ctk.CTkOptionMenu,
        ctk.CTkCheckBox,
        ctk.CTkSwitch,
        ctk.CTkRadioButton,
        ctk.CTkSegmentedButton,
    )

    stack: List[tk.Misc] = [root_widget]
    while stack:
        w = stack.pop()
        try:
            if not w.winfo_exists():
                continue
            if getattr(w, "_skip_global_font", False):
                continue

            if isinstance(w, ctk.CTkTextbox):
                apply_theme_to_textbox(w, clean)
                continue

            if isinstance(w, font_widgets):
                try:
                    cur_font = w.cget("font")
                except Exception:
                    cur_font = None

                if isinstance(cur_font, ctk.CTkFont):
                    orig_spec = getattr(w, "_orig_font_spec", None)
                    if orig_spec is None:
                        orig_fam = str(cur_font.cget("family") or "Segoe UI")
                        orig_sz = int(cur_font.cget("size") or 13)
                        orig_wt = str(cur_font.cget("weight") or "normal")
                        orig_spec = (orig_fam, orig_sz, orig_wt)
                        try:
                            w._orig_font_spec = orig_spec
                        except Exception:
                            pass
                    orig_fam, orig_sz, orig_wt = orig_spec
                    # Preserva fontes monoespaçadas explícitas (ex.: campos de código HEX)
                    if orig_fam.lower() not in ("consolas", "courier new"):
                        delta = menu_delta if isinstance(w, ctk.CTkButton) else ui_delta
                        new_sz = max(9, min(32, orig_sz + delta))
                        new_wt = "bold" if (orig_wt == "bold" or ui_bold) else "normal"
                        cur_state = (
                            str(cur_font.cget("family") or ""),
                            int(cur_font.cget("size") or 0),
                            str(cur_font.cget("weight") or "normal"),
                        )
                        if cur_state != (ui_fam, new_sz, new_wt):
                            cur_font.configure(family=ui_fam, size=new_sz, weight=new_wt)

            for child in w.winfo_children():
                stack.append(child)
        except Exception:
            continue

