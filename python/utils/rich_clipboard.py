"""
Utilitário de área de transferência multi-formato (Windows Clipboard + serialização portátil)
para copiar e transferir texto formatado e imagens embutidas das notas para aplicativos
externos — incluindo Microsoft Word, Outlook, LibreOffice, navegadores (Chrome, Edge, Firefox)
e páginas/editores web (Google Docs, Gmail, Notion, WhatsApp Web, contenteditable).

Formatos gravados simultaneamente em transação atômica na área de transferência do Windows:
- Seleção mista (texto + imagens) ou texto com formatação rica:
  1. `Rich Text Format` (CF_RTF): texto formatado + imagens embutidas em hexadecimal
     (`\\pict\\pngblip` / `\\pict\\jpegblip`), formato preferido pelo Microsoft Word Desktop
     sem depender de caminhos locais.
  2. `HTML Format` (CF_HTML): HTML UTF-8 com offsets exatos em bytes e imagens embutidas
     via Data URI (`<img src="data:image/...;base64,...">`), ideal para navegadores e editores web.
  3. `CF_UNICODETEXT` (13): texto puro UTF-16LE para Bloco de Notas, terminais e reconciliação.
- Seleção contendo somente 1 imagem (ou botão Copiar do card / visualizador):
  1. `CF_DIB` (8): bitmap nativo para Paint, Word, WhatsApp, PowerPoint, ImageGrab.
  2. `PNG`: preserva transparência alfa em Chrome, Edge, Discord, Figma, Word moderno.
  3. `Rich Text Format` (CF_RTF): imagem embutida para Word / WordPad / Outlook.
  4. `HTML Format` (CF_HTML): `<img src="data:image/...;base64,...">` para navegadores/web.
"""

import base64
import ctypes
import hashlib
import html
from html.parser import HTMLParser
import io
import logging
import os
import re
import time
from typing import Any, Dict, List, Optional, Sequence, Set, Tuple, Union
from PIL import Image

logger = logging.getLogger(__name__)

# Formatos padrão Win32
CF_DIB = 8
CF_UNICODETEXT = 13

# Formatos registrados Win32
FORMAT_RTF = "Rich Text Format"
FORMAT_HTML = "HTML Format"
FORMAT_PNG = "PNG"

# Largura máxima de exibição (px @ 96 DPI) no Word/HTML mantendo resolução binária original intacta
MAX_EXPORT_DISPLAY_WIDTH_PX = 600
# Limite seguro por imagem embutida na área de transferência (evita estourar RAM com arquivos gigantes)
MAX_EMBED_IMAGE_BYTES = 25 * 1024 * 1024


def compute_pil_rgb_sha256(img: Image.Image) -> str:
    """Calcula assinatura determinística dos pixels RGB para reconciliar CF_DIB com o clipboard interno."""
    try:
        rgb = img.convert("RGB")
        h = hashlib.sha256()
        h.update(f"{rgb.width}x{rgb.height}:".encode("ascii"))
        h.update(rgb.tobytes())
        return h.hexdigest()
    except Exception:
        return ""


def read_image_bytes_safe(abs_path: Optional[str], max_bytes: int = MAX_EMBED_IMAGE_BYTES) -> Optional[bytes]:
    if not abs_path or not os.path.isfile(abs_path):
        return None
    try:
        if os.path.getsize(abs_path) > max_bytes:
            return None
        with open(abs_path, "rb") as f:
            return f.read()
    except Exception:
        return None


def prepare_embedded_image(
    raw_bytes: Optional[bytes] = None,
    abs_path: Optional[str] = None,
    include_dib_and_png: bool = False,
) -> Optional[Dict[str, Any]]:
    """
    Normaliza os dados binários de uma imagem em memória para incorporação direta em:
    - HTML (`data:image/png;base64,...` ou `data:image/jpeg;base64,...`)
    - RTF (`\\pngblip` ou `\\jpegblip` com dimensões proporcionais)
    - Opcionalmente `CF_DIB` e `PNG` brutos para cópia de imagem isolada.

    Não depende de caminhos locais após a leitura dos bytes.
    """
    data = raw_bytes if raw_bytes else read_image_bytes_safe(abs_path)
    if not data:
        return None

    try:
        with Image.open(io.BytesIO(data)) as im:
            orig_fmt = (im.format or "").upper()
            orig_w, orig_h = im.size
            if orig_w <= 0 or orig_h <= 0:
                return None

            # Dimensões proporcionais para página (Word A4 / navegadores), preservando bytes originais
            if orig_w > MAX_EXPORT_DISPLAY_WIDTH_PX:
                scale = MAX_EXPORT_DISPLAY_WIDTH_PX / float(orig_w)
                disp_w = MAX_EXPORT_DISPLAY_WIDTH_PX
                disp_h = max(1, int(round(orig_h * scale)))
            else:
                disp_w = int(orig_w)
                disp_h = int(orig_h)

            rgb_hash = ""
            dib_bytes: Optional[bytes] = None
            png_bytes: Optional[bytes] = None

            if orig_fmt == "JPEG" and im.mode in ("RGB", "L", "CMYK"):
                # JPEG nativo: compacto e 100% suportado em HTML (image/jpeg) e RTF (\jpegblip)
                embed_mime = "image/jpeg"
                embed_bytes = data
                rtf_blip = "jpegblip"
            elif orig_fmt == "PNG":
                embed_mime = "image/png"
                embed_bytes = data
                rtf_blip = "pngblip"
                png_bytes = data
            else:
                # Converte BMP, WEBP, GIF, TIFF etc. para PNG universal em memória
                out_png = io.BytesIO()
                conv = im.convert("RGBA") if "A" in im.getbands() else im.convert("RGB")
                conv.save(out_png, format="PNG")
                embed_bytes = out_png.getvalue()
                embed_mime = "image/png"
                rtf_blip = "pngblip"
                png_bytes = embed_bytes

            if include_dib_and_png:
                rgb = im.convert("RGB")
                rgb_hash = compute_pil_rgb_sha256(rgb)
                buf_bmp = io.BytesIO()
                rgb.save(buf_bmp, format="BMP")
                dib_bytes = buf_bmp.getvalue()[14:]  # Remove BITMAPFILEHEADER (14 bytes)

                if png_bytes is None:
                    buf_png = io.BytesIO()
                    conv_p = im.convert("RGBA") if "A" in im.getbands() else rgb
                    conv_p.save(buf_png, format="PNG")
                    png_bytes = buf_png.getvalue()

        b64_str = base64.b64encode(embed_bytes).decode("ascii")
        return {
            "orig_w": int(orig_w),
            "orig_h": int(orig_h),
            "disp_w": int(disp_w),
            "disp_h": int(disp_h),
            "mime": embed_mime,
            "data_uri": f"data:{embed_mime};base64,{b64_str}",
            "rtf_blip": rtf_blip,
            "embed_bytes": embed_bytes,
            "dib_bytes": dib_bytes,
            "png_bytes": png_bytes,
            "rgb_hash": rgb_hash,
        }
    except Exception as e:
        logger.warning("Falha ao preparar imagem embutida para clipboard: %s", e)
        return None


# ==============================================================================
# Parser de estilos e divisão em linhas/parágrafos preservando posicionamento
# ==============================================================================


def _parse_segment_style(
    tags: Sequence[str],
    base_family: str,
    base_size: int,
) -> Dict[str, Any]:
    bold = False
    italic = False
    underline = False
    overstrike = False
    family = base_family
    size = int(base_size)

    for tag in tags or ():
        if tag == "rt_bold":
            bold = True
        elif tag == "rt_italic":
            italic = True
        elif tag == "rt_underline":
            underline = True
        elif tag == "rt_overstrike":
            overstrike = True
        elif tag.startswith("rt_family::"):
            fam = tag[len("rt_family::"):].strip()
            if fam:
                family = fam
        elif tag.startswith("rt_size::"):
            try:
                size = max(8, min(72, int(tag[len("rt_size::"):])))
            except ValueError:
                pass

    return {
        "bold": bold,
        "italic": italic,
        "underline": underline,
        "overstrike": overstrike,
        "family": family,
        "size": size,
    }


def _split_segments_into_lines(segments: Sequence[Dict[str, Any]]) -> List[Dict[str, Any]]:
    """
    Agrupa segmentos ordenados (texto + imagens) em linhas/parágrafos preservando
    exatamente cada quebra de linha (`\\n`), alinhamento e posição das imagens.
    """
    lines: List[Dict[str, Any]] = [{"align": "left", "items": []}]

    for seg in segments:
        seg_type = seg.get("type")
        seg_align = str(seg.get("align") or "left").lower()
        if seg_align not in ("left", "center", "right"):
            seg_align = "left"

        if seg_type == "text":
            txt = str(seg.get("text") or "")
            if not txt:
                continue
            if "\r" in txt:
                txt = txt.replace("\r\n", "\n").replace("\r", "\n")
            tags = tuple(seg.get("tags") or ())
            parts = txt.split("\n")
            for idx_part, part in enumerate(parts):
                if idx_part > 0:
                    lines.append({"align": seg_align, "items": []})
                elif seg_align != "left" and lines[-1]["align"] == "left":
                    lines[-1]["align"] = seg_align
                if part:
                    lines[-1]["items"].append({"type": "text", "text": part, "tags": tags})

        elif seg_type == "image":
            if seg_align != "left" and lines[-1]["align"] == "left":
                lines[-1]["align"] = seg_align
            lines[-1]["items"].append(seg)

    return lines


# ==============================================================================
# Serialização HTML Format (CF_HTML) para navegadores, páginas web e editores HTML
# ==============================================================================


def _escape_html_preserving_spaces(text: str) -> str:
    escaped = html.escape(text, quote=False)
    # Preserva tabulações e espaços múltiplos mesmo em editores que ignoram white-space
    escaped = escaped.replace("\t", "&nbsp;&nbsp;&nbsp;&nbsp;")
    escaped = re.sub(r" {2,}", lambda m: "&nbsp;" * (len(m.group(0)) - 1) + " ", escaped)
    if escaped.startswith(" "):
        escaped = "&nbsp;" + escaped[1:]
    return escaped


def _render_html_text_run(
    text: str,
    tags: Sequence[str],
    base_family: str,
    base_size: int,
) -> str:
    st = _parse_segment_style(tags, base_family=base_family, base_size=base_size)
    inner = _escape_html_preserving_spaces(text)

    if st["overstrike"]:
        inner = f"<s>{inner}</s>"
    if st["underline"]:
        inner = f"<u>{inner}</u>"
    if st["italic"]:
        inner = f"<em>{inner}</em>"
    if st["bold"]:
        inner = f"<strong>{inner}</strong>"

    styles: List[str] = []
    if st["family"] != base_family:
        fam_safe = html.escape(st["family"], quote=True).replace("'", "")
        styles.append(f"font-family:'{fam_safe}', sans-serif")
    if st["size"] != int(base_size):
        styles.append(f"font-size:{st['size']}px")

    if styles:
        inner = f"<span style=\"{'; '.join(styles)};\">{inner}</span>"
    return inner


def segments_to_html_fragment(
    segments: Sequence[Dict[str, Any]],
    base_family: str = "Segoe UI",
    base_size: int = 15,
    prepared_images: Optional[Dict[int, Dict[str, Any]]] = None,
) -> str:
    """
    Converte segmentos ordenados (texto + formatação + imagens) em fragmento HTML
    autossuficiente com imagens embutidas em Data URI (`data:image/...;base64,...`).
    """
    lines = _split_segments_into_lines(segments)
    has_images = any(seg.get("type") == "image" for seg in segments)
    base_fam_safe = html.escape(base_family or "Segoe UI", quote=True).replace("'", "")
    base_sz = int(base_size or 15)

    # Mapeia id(seg) -> imagem já preparada (evita reprocessar quando HTML e RTF são gerados juntos)
    prep_cache = prepared_images if prepared_images is not None else {}

    def _get_prepared(seg: Dict[str, Any]) -> Optional[Dict[str, Any]]:
        sid = id(seg)
        if sid not in prep_cache:
            prep_cache[sid] = prepare_embedded_image(
                raw_bytes=seg.get("raw_bytes"),
                abs_path=seg.get("abs_path"),
                include_dib_and_png=False,
            )
        return prep_cache[sid]

    # Caso inline (1 linha única sem imagens): evita quebrar parágrafo ao colar no meio de uma frase
    if len(lines) == 1 and not has_images:
        runs = [
            _render_html_text_run(item["text"], item.get("tags", ()), base_family, base_sz)
            for item in lines[0]["items"]
            if item.get("type") == "text"
        ]
        body = "".join(runs)
        return (
            f"<span style=\"font-family:'{base_fam_safe}', sans-serif; "
            f"font-size:{base_sz}px; white-space:pre-wrap;\">{body}</span>"
        )

    blocks: List[str] = []
    for line in lines:
        align = line["align"]
        items = line["items"]

        if not items:
            blocks.append(
                f"<p style=\"margin:0 0 2px 0; font-family:'{base_fam_safe}', sans-serif; "
                f"font-size:{base_sz}px; text-align:{align};\"><br></p>"
            )
            continue

        parts_html: List[str] = []
        only_imgs = all(it.get("type") == "image" for it in items)
        for item in items:
            if item.get("type") == "text":
                parts_html.append(
                    _render_html_text_run(item["text"], item.get("tags", ()), base_family, base_sz)
                )
            elif item.get("type") == "image":
                prep = _get_prepared(item)
                if not prep:
                    continue
                alt_txt = html.escape(str(item.get("name") or "imagem"), quote=True)
                disp_w = prep["disp_w"]
                disp_h = prep["disp_h"]
                display_css = "block" if only_imgs and len(items) == 1 else "inline-block"
                margin_css = "margin:0 auto;" if (display_css == "block" and align == "center") else (
                    "margin-left:auto;" if (display_css == "block" and align == "right") else ""
                )
                parts_html.append(
                    f"<img src=\"{prep['data_uri']}\" alt=\"{alt_txt}\" "
                    f"width=\"{disp_w}\" height=\"{disp_h}\" "
                    f"style=\"max-width:100%; height:auto; display:{display_css}; "
                    f"vertical-align:middle; {margin_css}\" />"
                )

        if not parts_html:
            continue

        p_margin = "6px 0" if only_imgs else "0 0 2px 0"
        blocks.append(
            f"<p style=\"margin:{p_margin}; font-family:'{base_fam_safe}', sans-serif; "
            f"font-size:{base_sz}px; text-align:{align}; white-space:pre-wrap;\">"
            f"{''.join(parts_html)}</p>"
        )

    return "\r\n".join(blocks)


def build_cf_html(html_fragment: str) -> bytes:
    """
    Empacota um fragmento HTML no formato oficial Windows `HTML Format` (CF_HTML Version:0.9),
    calculando todos os offsets estritamente em BYTES UTF-8.
    """
    prefix = (
        "<!DOCTYPE html>\r\n"
        "<html>\r\n"
        "<head><meta charset=\"utf-8\"></head>\r\n"
        "<body>\r\n"
        "<!--StartFragment-->"
    ).encode("utf-8")
    fragment_bytes = (html_fragment or "").encode("utf-8")
    suffix = (
        "<!--EndFragment-->\r\n"
        "</body>\r\n"
        "</html>\r\n"
    ).encode("utf-8")

    header_template = (
        "Version:0.9\r\n"
        "StartHTML:{start_html:010d}\r\n"
        "EndHTML:{end_html:010d}\r\n"
        "StartFragment:{start_frag:010d}\r\n"
        "EndFragment:{end_frag:010d}\r\n"
    )
    dummy_len = len(
        header_template.format(
            start_html=0,
            end_html=0,
            start_frag=0,
            end_frag=0,
        ).encode("ascii")
    )

    start_html = dummy_len
    start_frag = start_html + len(prefix)
    end_frag = start_frag + len(fragment_bytes)
    end_html = end_frag + len(suffix)

    header = header_template.format(
        start_html=start_html,
        end_html=end_html,
        start_frag=start_frag,
        end_frag=end_frag,
    ).encode("ascii")

    return header + prefix + fragment_bytes + suffix


# ==============================================================================
# Serialização Rich Text Format (CF_RTF) para Microsoft Word / Office / LibreOffice
# ==============================================================================


def _rtf_escape_text(text: str) -> str:
    """Escapa texto Unicode arbitrário (inclusive acentos PT-BR e emojis) para RTF 1.9.1 (\\uc1)."""
    out: List[str] = []
    for ch in text:
        code = ord(ch)
        if ch == "\\":
            out.append("\\\\")
        elif ch == "{":
            out.append("\\{")
        elif ch == "}":
            out.append("\\}")
        elif ch == "\t":
            out.append("\\tab ")
        elif 32 <= code <= 126:
            out.append(ch)
        elif code < 32:
            # Ignora caracteres de controle isolados que possam quebrar o parser RTF
            continue
        elif code <= 0xFFFF:
            signed = code - 65536 if code > 32767 else code
            out.append(f"\\u{signed}?")
        else:
            # Fora do BMP (ex.: emojis): emite par substituto UTF-16 conforme padrão Microsoft Word
            u16 = ch.encode("utf-16-le")
            for i in range(0, len(u16), 2):
                unit = u16[i] | (u16[i + 1] << 8)
                signed = unit - 65536 if unit > 32767 else unit
                out.append(f"\\u{signed}?")
    return "".join(out)


def _px_to_rtf_half_points(size_px: int) -> int:
    """Converte tamanho em px (96 DPI) para half-points RTF (1px = 0.75pt = 1.5 half-points)."""
    return max(12, int(round(int(size_px) * 1.5)))


def _format_hex_lines(raw_bytes: bytes, line_len: int = 128) -> str:
    hx = raw_bytes.hex()
    return "\r\n".join(hx[i:i + line_len] for i in range(0, len(hx), line_len))


def segments_to_rtf(
    segments: Sequence[Dict[str, Any]],
    base_family: str = "Segoe UI",
    base_size: int = 15,
    prepared_images: Optional[Dict[int, Dict[str, Any]]] = None,
) -> bytes:
    """
    Converte segmentos ordenados (texto + formatação + imagens) em documento RTF 1.9.1
    (ASCII bytes) com imagens incorporadas em hexadecimal via `\\pict\\pngblip` / `\\pict\\jpegblip`.
    """
    base_fam = (base_family or "Segoe UI").strip() or "Segoe UI"
    base_sz = int(base_size or 15)
    lines = _split_segments_into_lines(segments)
    has_images = any(seg.get("type") == "image" for seg in segments)
    prep_cache = prepared_images if prepared_images is not None else {}

    def _get_prepared(seg: Dict[str, Any]) -> Optional[Dict[str, Any]]:
        sid = id(seg)
        if sid not in prep_cache:
            prep_cache[sid] = prepare_embedded_image(
                raw_bytes=seg.get("raw_bytes"),
                abs_path=seg.get("abs_path"),
                include_dib_and_png=False,
            )
        return prep_cache[sid]

    # Constrói tabela de fontes dinâmica (\fonttbl)
    font_list: List[str] = [base_fam]
    font_idx_map: Dict[str, int] = {base_fam: 0}
    for seg in segments:
        if seg.get("type") == "text":
            for tag in seg.get("tags") or ():
                if tag.startswith("rt_family::"):
                    fam = tag[len("rt_family::"):].strip()
                    if fam and fam not in font_idx_map:
                        font_idx_map[fam] = len(font_list)
                        font_list.append(fam)

    fonttbl_entries = []
    for f_i, fam_name in enumerate(font_list):
        safe_fam = _rtf_escape_text(fam_name.replace(";", ""))
        fonttbl_entries.append(f"{{\\f{f_i}\\fnil\\fcharset0 {safe_fam};}}")

    align_map = {
        "left": "\\ql",
        "center": "\\qc",
        "right": "\\qr",
    }

    body_parts: List[str] = []
    inline_single_line = len(lines) == 1 and not has_images

    for idx_line, line in enumerate(lines):
        align_cmd = align_map.get(line["align"], "\\ql")
        if not inline_single_line:
            body_parts.append(f"\\pard{align_cmd}\\sa60\\sl276\\slmult1 ")

        for item in line["items"]:
            if item.get("type") == "text":
                st = _parse_segment_style(item.get("tags", ()), base_family=base_fam, base_size=base_sz)
                f_idx = font_idx_map.get(st["family"], 0)
                fs_val = _px_to_rtf_half_points(st["size"])
                ctrl = [f"\\f{f_idx}", f"\\fs{fs_val}"]
                if st["bold"]:
                    ctrl.append("\\b")
                if st["italic"]:
                    ctrl.append("\\i")
                if st["underline"]:
                    ctrl.append("\\ul")
                if st["overstrike"]:
                    ctrl.append("\\strike")
                escaped_txt = _rtf_escape_text(item["text"])
                body_parts.append("{" + "".join(ctrl) + " " + escaped_txt + "}")

            elif item.get("type") == "image":
                prep = _get_prepared(item)
                if not prep:
                    continue
                blip = prep["rtf_blip"]  # "pngblip" ou "jpegblip"
                # 1 px @ 96 DPI = 15 twips (1440 / 96)
                goal_w = max(15, int(round(prep["disp_w"] * 15)))
                goal_h = max(15, int(round(prep["disp_h"] * 15)))
                hex_payload = _format_hex_lines(prep["embed_bytes"])
                body_parts.append(
                    f"{{\\pict\\{blip}\\picw{prep['orig_w']}\\pich{prep['orig_h']}"
                    f"\\picwgoal{goal_w}\\pichgoal{goal_h}\\picscalex100\\picscaley100 \r\n"
                    f"{hex_payload}}}"
                )

        if not inline_single_line and idx_line < len(lines) - 1:
            body_parts.append("\\par\r\n")

    rtf_doc = (
        "{\\rtf1\\ansi\\ansicpg1252\\deff0\\nouicompat\r\n"
        "{\\fonttbl" + "".join(fonttbl_entries) + "}\r\n"
        "\\viewkind4\\uc1\r\n"
        + "".join(body_parts)
        + "\r\n}"
    )
    return rtf_doc.encode("ascii", errors="ignore")


# ==============================================================================
# Acesso nativo à área de transferência do Windows (Win32 ctypes 64-bit safe)
# ==============================================================================


def _get_win32_clipboard_apis():
    from ctypes import wintypes

    kernel32 = ctypes.windll.kernel32
    user32 = ctypes.windll.user32

    kernel32.GlobalAlloc.argtypes = [wintypes.UINT, ctypes.c_size_t]
    kernel32.GlobalAlloc.restype = ctypes.c_void_p
    kernel32.GlobalLock.argtypes = [ctypes.c_void_p]
    kernel32.GlobalLock.restype = ctypes.c_void_p
    kernel32.GlobalUnlock.argtypes = [ctypes.c_void_p]
    kernel32.GlobalUnlock.restype = wintypes.BOOL
    kernel32.GlobalFree.argtypes = [ctypes.c_void_p]
    kernel32.GlobalFree.restype = ctypes.c_void_p
    kernel32.GlobalSize.argtypes = [ctypes.c_void_p]
    kernel32.GlobalSize.restype = ctypes.c_size_t

    user32.RegisterClipboardFormatW.argtypes = [wintypes.LPCWSTR]
    user32.RegisterClipboardFormatW.restype = wintypes.UINT
    user32.IsClipboardFormatAvailable.argtypes = [wintypes.UINT]
    user32.IsClipboardFormatAvailable.restype = wintypes.BOOL
    user32.OpenClipboard.argtypes = [wintypes.HWND]
    user32.OpenClipboard.restype = wintypes.BOOL
    user32.EmptyClipboard.argtypes = []
    user32.EmptyClipboard.restype = wintypes.BOOL
    user32.SetClipboardData.argtypes = [wintypes.UINT, ctypes.c_void_p]
    user32.SetClipboardData.restype = ctypes.c_void_p
    user32.GetClipboardData.argtypes = [wintypes.UINT]
    user32.GetClipboardData.restype = ctypes.c_void_p
    user32.CloseClipboard.argtypes = []
    user32.CloseClipboard.restype = wintypes.BOOL

    return kernel32, user32


def _resolve_win32_format_id(user32, fmt: Union[int, str]) -> int:
    if isinstance(fmt, int):
        return fmt
    return int(user32.RegisterClipboardFormatW(str(fmt)))


def _open_win32_clipboard_with_retry(user32, retries: int = 5, delay_s: float = 0.015) -> bool:
    for _ in range(retries):
        if user32.OpenClipboard(None):
            return True
        time.sleep(delay_s)
    return False


def write_windows_clipboard_formats(formats: Sequence[Tuple[Union[int, str], bytes]]) -> bool:
    """
    Grava múltiplos formatos simultaneamente na área de transferência do Windows em uma
    única transação atômica (`OpenClipboard -> EmptyClipboard -> SetClipboardData... -> CloseClipboard`).
    """
    if os.name != "nt" or not formats:
        return False

    GMEM_MOVEABLE = 0x0002
    try:
        kernel32, user32 = _get_win32_clipboard_apis()
        if not _open_win32_clipboard_with_retry(user32):
            return False

        wrote_any = False
        try:
            user32.EmptyClipboard()
            for fmt, payload in formats:
                if not payload:
                    continue
                fmt_id = _resolve_win32_format_id(user32, fmt)
                if not fmt_id:
                    continue

                h_mem = kernel32.GlobalAlloc(GMEM_MOVEABLE, len(payload))
                if not h_mem:
                    continue
                ownership_transferred = False
                try:
                    ptr = kernel32.GlobalLock(h_mem)
                    if not ptr:
                        continue
                    try:
                        ctypes.memmove(ptr, payload, len(payload))
                    finally:
                        kernel32.GlobalUnlock(h_mem)

                    if user32.SetClipboardData(fmt_id, h_mem):
                        ownership_transferred = True
                        wrote_any = True
                finally:
                    if h_mem and not ownership_transferred:
                        kernel32.GlobalFree(h_mem)
        finally:
            user32.CloseClipboard()
        return wrote_any
    except Exception as e:
        logger.warning("Falha ao gravar múltiplos formatos no clipboard do Windows: %s", e)
        return False


def has_windows_clipboard_format(fmt: Union[int, str]) -> bool:
    """Verifica em O(1) (sem abrir o clipboard) se um formato está disponível no Windows."""
    if os.name != "nt":
        return False
    try:
        _kernel32, user32 = _get_win32_clipboard_apis()
        fmt_id = _resolve_win32_format_id(user32, fmt)
        if not fmt_id:
            return False
        return bool(user32.IsClipboardFormatAvailable(fmt_id))
    except Exception:
        return False


def read_windows_clipboard_format(fmt: Union[int, str]) -> Optional[bytes]:
    """Lê os bytes brutos de um formato específico atualmente presente no clipboard do Windows."""
    if os.name != "nt":
        return None
    try:
        kernel32, user32 = _get_win32_clipboard_apis()
        fmt_id = _resolve_win32_format_id(user32, fmt)
        if not fmt_id or not user32.IsClipboardFormatAvailable(fmt_id):
            return None
        if not _open_win32_clipboard_with_retry(user32):
            return None
        try:
            h_mem = user32.GetClipboardData(fmt_id)
            if not h_mem:
                return None
            size = int(kernel32.GlobalSize(h_mem))
            if size <= 0:
                return None
            ptr = kernel32.GlobalLock(h_mem)
            if not ptr:
                return None
            try:
                raw = ctypes.string_at(ptr, size)
            finally:
                kernel32.GlobalUnlock(h_mem)
            return raw
        finally:
            user32.CloseClipboard()
    except Exception as e:
        logger.warning("Falha ao ler formato %r do clipboard do Windows: %s", fmt, e)
        return None


# ==============================================================================
# Operações de alto nível: cópia multi-formato e importação de CF_HTML externo
# ==============================================================================


def copy_single_image_to_system_clipboard(
    abs_path: Optional[str],
    display_name: str = "imagem.png",
    raw_bytes: Optional[bytes] = None,
) -> Tuple[bool, str]:
    """
    Copia uma única imagem para o clipboard do Windows em todos os formatos compatíveis:
    `CF_DIB`, `PNG`, `Rich Text Format` (Word/Office) e `HTML Format` (navegadores/web).
    NÃO grava `CF_UNICODETEXT` para que apps gráficos e o próprio DailyNotes tratem como imagem pura.
    Retorna `(sucesso_win32, rgb_sha256)`.
    """
    prep = prepare_embedded_image(
        raw_bytes=raw_bytes,
        abs_path=abs_path,
        include_dib_and_png=True,
    )
    if prep is None:
        return (False, "")

    seg = {
        "type": "image",
        "name": display_name or "imagem.png",
        "abs_path": abs_path or "",
        "raw_bytes": prep["embed_bytes"],
        "align": "left",
    }
    prep_cache = {id(seg): prep}

    rtf_bytes = segments_to_rtf([seg], prepared_images=prep_cache)
    html_frag = segments_to_html_fragment([seg], prepared_images=prep_cache)
    cf_html_bytes = build_cf_html(html_frag)

    formats: List[Tuple[Union[int, str], bytes]] = []
    if prep["dib_bytes"]:
        formats.append((CF_DIB, prep["dib_bytes"]))
    if prep["png_bytes"]:
        formats.append((FORMAT_PNG, prep["png_bytes"]))
    if rtf_bytes:
        formats.append((FORMAT_RTF, rtf_bytes + b"\x00"))
    if cf_html_bytes:
        formats.append((FORMAT_HTML, cf_html_bytes + b"\x00"))

    ok = write_windows_clipboard_formats(formats)
    return (ok, prep["rgb_hash"])


def copy_rich_segments_to_system_clipboard(
    segments: Sequence[Dict[str, Any]],
    plain_text: str,
    base_family: str = "Segoe UI",
    base_size: int = 15,
) -> bool:
    """
    Copia conteúdo misto (texto + formatação + imagens) para o clipboard do Windows em:
    1. `Rich Text Format` (Microsoft Word / Outlook Desktop / WordPad / LibreOffice)
    2. `HTML Format` (Chrome, Edge, Firefox, Google Docs, Gmail, Notion, páginas web)
    3. `CF_UNICODETEXT` (Bloco de Notas, terminais e reconciliação interna)
    """
    prep_cache: Dict[int, Dict[str, Any]] = {}
    for seg in segments:
        if seg.get("type") == "image":
            prep_cache[id(seg)] = prepare_embedded_image(
                raw_bytes=seg.get("raw_bytes"),
                abs_path=seg.get("abs_path"),
                include_dib_and_png=False,
            )

    rtf_bytes = segments_to_rtf(
        segments,
        base_family=base_family,
        base_size=base_size,
        prepared_images=prep_cache,
    )
    html_frag = segments_to_html_fragment(
        segments,
        base_family=base_family,
        base_size=base_size,
        prepared_images=prep_cache,
    )
    cf_html_bytes = build_cf_html(html_frag)

    norm_plain = (plain_text or "").replace("\r\n", "\n").replace("\r", "\n")
    win_plain = norm_plain.replace("\n", "\r\n")
    unicode_bytes = win_plain.encode("utf-16-le") + b"\x00\x00"

    formats: List[Tuple[Union[int, str], bytes]] = []
    if rtf_bytes:
        formats.append((FORMAT_RTF, rtf_bytes + b"\x00"))
    if cf_html_bytes:
        formats.append((FORMAT_HTML, cf_html_bytes + b"\x00"))
    formats.append((CF_UNICODETEXT, unicode_bytes))

    return write_windows_clipboard_formats(formats)


# ==============================================================================
# Leitura opcional de CF_HTML externo contendo <img src="data:image/...">
# ==============================================================================


_DATA_URI_IMG_RE = re.compile(
    r"^data:image/(png|jpeg|jpg|gif|webp|bmp);base64,([A-Za-z0-9+/=\s]+)$",
    re.IGNORECASE,
)


class _CFHTMLSegmentParser(HTMLParser):
    """Parser leve para extrair texto, estilos básicos e imagens data-URI de HTML copiado de fora."""

    BLOCK_TAGS = frozenset({"p", "div", "li", "h1", "h2", "h3", "h4", "h5", "h6", "tr", "blockquote"})
    SKIP_TAGS = frozenset({"script", "style", "head", "title", "meta", "link"})

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.segments: List[Dict[str, Any]] = []
        self.has_image = False
        self._skip_depth = 0
        self._style_stack: List[Tuple[str, Set[str]]] = []
        self._block_open_count = 0

    def _current_tags(self) -> Tuple[str, ...]:
        acc: Set[str] = set()
        for _tag, tset in self._style_stack:
            acc.update(tset)
        return tuple(sorted(acc))

    def _append_text(self, text: str, tags: Optional[Tuple[str, ...]] = None):
        if not text:
            return
        t = self._current_tags() if tags is None else tags
        if self.segments and self.segments[-1]["type"] == "text" and self.segments[-1]["tags"] == t:
            self.segments[-1]["text"] += text
        else:
            self.segments.append({"type": "text", "text": text, "tags": t})

    def _ensure_newline_if_needed(self):
        if not self.segments:
            return
        last = self.segments[-1]
        if last["type"] == "image":
            self._append_text("\n", tags=())
        elif last["type"] == "text" and not last["text"].endswith("\n"):
            self._append_text("\n", tags=())

    def handle_starttag(self, tag: str, attrs: List[Tuple[str, Optional[str]]]):
        tag_l = tag.lower()
        if tag_l in self.SKIP_TAGS:
            self._skip_depth += 1
            return
        if self._skip_depth > 0:
            return

        attr_map = {k.lower(): (v or "") for k, v in attrs}
        if tag_l == "br":
            self._append_text("\n", tags=())
            return

        if tag_l in self.BLOCK_TAGS:
            if self._block_open_count > 0 or self.segments:
                self._ensure_newline_if_needed()
            self._block_open_count += 1

        added: Set[str] = set()
        if tag_l in ("b", "strong"):
            added.add("rt_bold")
        elif tag_l in ("i", "em"):
            added.add("rt_italic")
        elif tag_l == "u":
            added.add("rt_underline")
        elif tag_l in ("s", "strike", "del"):
            added.add("rt_overstrike")

        style_attr = attr_map.get("style", "")
        if style_attr:
            st_low = style_attr.lower()
            if "font-weight" in st_low and ("bold" in st_low or "700" in st_low or "600" in st_low):
                added.add("rt_bold")
            if "font-style" in st_low and "italic" in st_low:
                added.add("rt_italic")
            if "text-decoration" in st_low:
                if "underline" in st_low:
                    added.add("rt_underline")
                if "line-through" in st_low:
                    added.add("rt_overstrike")

        if added:
            self._style_stack.append((tag_l, added))

        if tag_l == "img":
            src = attr_map.get("src", "").strip()
            alt = attr_map.get("alt", "").strip() or "imagem.png"
            m = _DATA_URI_IMG_RE.match(src)
            if m:
                ext_raw = m.group(1).lower()
                ext = ".jpg" if ext_raw in ("jpeg", "jpg") else f".{ext_raw}"
                b64_clean = re.sub(r"\s+", "", m.group(2))
                try:
                    img_bytes = base64.b64decode(b64_clean, validate=True)
                    if img_bytes and len(img_bytes) <= MAX_EMBED_IMAGE_BYTES:
                        fname = alt if os.path.splitext(alt)[1] else f"{alt}{ext}"
                        self.segments.append(
                            {
                                "type": "image",
                                "path": "",
                                "name": fname,
                                "abs_path": "",
                                "raw_bytes": img_bytes,
                            }
                        )
                        self.has_image = True
                except Exception:
                    pass

    def handle_endtag(self, tag: str):
        tag_l = tag.lower()
        if tag_l in self.SKIP_TAGS:
            self._skip_depth = max(0, self._skip_depth - 1)
            return
        if self._skip_depth > 0:
            return

        for idx in range(len(self._style_stack) - 1, -1, -1):
            if self._style_stack[idx][0] == tag_l:
                self._style_stack.pop(idx)
                break

        if tag_l in self.BLOCK_TAGS:
            self._block_open_count = max(0, self._block_open_count - 1)

    def handle_data(self, data: str):
        if self._skip_depth > 0 or not data:
            return
        norm = data.replace("\r\n", "\n").replace("\r", "\n")
        # Ignora espaços/quebras puramente de indentação entre blocos HTML
        if not norm.strip() and "\n" in norm:
            return
        self._append_text(norm)


def extract_segments_from_cf_html(cf_html_bytes: bytes) -> Optional[List[Dict[str, Any]]]:
    """
    Extrai segmentos `(texto, formatação, imagens embutidas data:image/...)` de um payload
    Windows `HTML Format` (CF_HTML). Retorna `None` se não contiver imagens embutidas.
    """
    if not cf_html_bytes:
        return None

    raw = cf_html_bytes.split(b"\x00", 1)[0]
    if b"data:image/" not in raw and b"DATA:IMAGE/" not in raw:
        return None

    # Tenta fatiar exatamente pelo intervalo StartFragment..EndFragment do cabeçalho CF_HTML
    fragment_bytes = raw
    try:
        header_head = raw[:512].decode("ascii", errors="ignore")
        m_sf = re.search(r"StartFragment:(\d+)", header_head)
        m_ef = re.search(r"EndFragment:(\d+)", header_head)
        if m_sf and m_ef:
            sf, ef = int(m_sf.group(1)), int(m_ef.group(1))
            if 0 <= sf < ef <= len(raw):
                fragment_bytes = raw[sf:ef]
    except Exception:
        fragment_bytes = raw

    html_str = fragment_bytes.decode("utf-8", errors="replace")
    parser = _CFHTMLSegmentParser()
    try:
        parser.feed(html_str)
        parser.close()
    except Exception:
        return None

    if not parser.has_image or not parser.segments:
        return None
    return parser.segments
