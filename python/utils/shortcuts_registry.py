"""
Registro central de todos os atalhos de teclado implementados no sistema.

Mantém uma fonte única de verdade para a janela "Atalhos do Sistema":
- Cada atalho declarado referencia os bindings e arquivos reais onde está implementado.
- Novos atalhos adicionados ao aplicativo devem ser registrados aqui (ou via `register_shortcut`).
- O módulo de testes (`tests/test_shortcuts.py`) valida automaticamente a sincronia entre este
  catálogo e os bindings reais presentes no código-fonte, garantindo que nenhum atalho
  inexistente seja exibido e que novos atalhos não sejam esquecidos na legenda.
"""

from dataclasses import dataclass
import re
from typing import Dict, List, Optional, Tuple

from utils.text_utils import normalize_text


@dataclass(frozen=True)
class ShortcutEntry:
    """Representa um atalho de teclado efetivamente implementado no aplicativo."""

    keys: str
    description: str
    category: str
    binding_markers: Tuple[str, ...] = ()
    source_files: Tuple[str, ...] = ()
    keywords: Tuple[str, ...] = ()


# Ordem oficial das categorias exibidas na janela "Atalhos do Sistema"
CATEGORY_META: List[Tuple[str, str]] = [
    ("Edição de Notas e Diário", "📝"),
    ("Formatação de Texto Rico", "🎨"),
    ("Dicionário e Sugestões de Palavras", "📖"),
    ("Pesquisa dentro da Nota", "🔍"),
    ("Campos de Data (Preenchimento Rápido)", "📅"),
    ("Tarefas, Agendamentos e Janelas", "⏰"),
]


def _default_shortcuts() -> List[ShortcutEntry]:
    """Retorna a relação completa e auditada de todos os atalhos implementados no sistema."""
    return [
        # 1. Edição de Notas e Diário
        ShortcutEntry(
            keys="Ctrl + S",
            description="Salvar imediatamente a anotação atual no Diário, em Notas & Pastas ou no leitor em modo edição.",
            category="Edição de Notas e Diário",
            binding_markers=("<Control-s>", "<Control-S>"),
            source_files=(
                "views/diary_view.py",
                "views/notes_view.py",
                "views/components/dialogs.py",
                "views/main_window.py",
            ),
            keywords=("salvar", "gravar", "nota", "diario", "arquivo"),
        ),
        ShortcutEntry(
            keys="Ctrl + Z",
            description="Desfazer a última alteração de texto, formatação ou imagem no editor.",
            category="Edição de Notas e Diário",
            binding_markers=("<Control-z>", "<<Undo>>"),
            source_files=("utils/syntax_highlighter.py",),
            keywords=("desfazer", "undo", "voltar", "historico"),
        ),
        ShortcutEntry(
            keys="Ctrl + Y / Ctrl + Shift + Z",
            description="Refazer uma alteração previamente desfeita no editor.",
            category="Edição de Notas e Diário",
            binding_markers=("<Control-y>", "<Control-Shift-z>", "<<Redo>>"),
            source_files=("utils/syntax_highlighter.py",),
            keywords=("refazer", "redo", "avancar", "historico"),
        ),
        ShortcutEntry(
            keys="Ctrl + A",
            description="Selecionar todo o conteúdo da nota ou do campo de texto atual.",
            category="Edição de Notas e Diário",
            binding_markers=("<Control-a>",),
            source_files=("views/components/task_dialogs.py",),
            keywords=("selecionar tudo", "selecionar", "tudo", "texto", "all"),
        ),
        ShortcutEntry(
            keys="Ctrl + C",
            description="Copiar o texto e/ou imagens selecionadas (mantendo formatação e imagens para colar em outros aplicativos).",
            category="Edição de Notas e Diário",
            binding_markers=("<<Copy>>", "<Control-c>"),
            source_files=(
                "views/components/note_images.py",
                "views/components/task_dialogs.py",
            ),
            keywords=("copiar", "copy", "imagem", "imagens", "word", "transferencia", "clipboard"),
        ),
        ShortcutEntry(
            keys="Ctrl + X",
            description="Recortar o texto e/ou imagens selecionadas para a área de transferência.",
            category="Edição de Notas e Diário",
            binding_markers=("<<Cut>>",),
            source_files=(
                "views/components/note_images.py",
                "utils/editor_history.py",
            ),
            keywords=("recortar", "cortar", "cut", "imagem", "mover"),
        ),
        ShortcutEntry(
            keys="Ctrl + V",
            description="Colar texto ou imagens (prints e arquivos) diretamente na posição do cursor.",
            category="Edição de Notas e Diário",
            binding_markers=("<<Paste>>",),
            source_files=(
                "views/diary_view.py",
                "views/notes_view.py",
                "views/components/dialogs.py",
            ),
            keywords=("colar", "paste", "imagem", "print", "captura", "clipboard"),
        ),
        ShortcutEntry(
            keys="F5",
            description="Inserir automaticamente a data e o horário atual na posição do cursor.",
            category="Edição de Notas e Diário",
            binding_markers=("<F5>",),
            source_files=("utils/editor_shortcuts.py",),
            keywords=("data", "hora", "horario", "carimbo", "timestamp", "hoje", "agora"),
        ),
        # 2. Formatação de Texto Rico
        ShortcutEntry(
            keys="Ctrl + B",
            description="Aplicar ou remover Negrito no texto selecionado (ou no texto a ser digitado).",
            category="Formatação de Texto Rico",
            binding_markers=("<Control-b>", "<Control-B>"),
            source_files=("utils/rich_text.py",),
            keywords=("negrito", "bold", "formatar", "destaque"),
        ),
        ShortcutEntry(
            keys="Ctrl + I",
            description="Aplicar ou remover Itálico no texto selecionado (ou no texto a ser digitado).",
            category="Formatação de Texto Rico",
            binding_markers=("<Control-i>", "<Control-I>"),
            source_files=("utils/rich_text.py",),
            keywords=("italico", "italic", "formatar"),
        ),
        ShortcutEntry(
            keys="Ctrl + U",
            description="Aplicar ou remover Sublinhado no texto selecionado (ou no texto a ser digitado).",
            category="Formatação de Texto Rico",
            binding_markers=("<Control-u>", "<Control-U>"),
            source_files=("utils/rich_text.py",),
            keywords=("sublinhado", "underline", "formatar"),
        ),
        ShortcutEntry(
            keys="Tab (em listas)",
            description="Avançar o item da lista multinível para um nível inferior na hierarquia (ex.: 2. → 1.1.).",
            category="Formatação de Texto Rico",
            binding_markers=("<Tab>",),
            source_files=("utils/multilevel_list.py",),
            keywords=("lista", "multinivel", "nivel", "recuo", "avancar", "indentar", "subitem", "tab"),
        ),
        ShortcutEntry(
            keys="Shift + Tab (em listas)",
            description="Retornar o item da lista multinível ao nível anterior na hierarquia (ex.: 1.1.1. → 1.2.).",
            category="Formatação de Texto Rico",
            binding_markers=("<Shift-Tab>", "<ISO_Left_Tab>"),
            source_files=("utils/multilevel_list.py",),
            keywords=("lista", "multinivel", "nivel", "recuo", "voltar", "diminuir", "outdent", "shift", "tab"),
        ),
        ShortcutEntry(
            keys="Shift + Enter (em listas)",
            description="Inserir um parágrafo ou observação entre itens de uma lista sem criar nova numeração.",
            category="Formatação de Texto Rico",
            binding_markers=("<Shift-Return>", "<Shift-KP_Enter>"),
            source_files=("utils/multilevel_list.py",),
            keywords=("lista", "multinivel", "paragrafo", "observacao", "quebra", "enter", "shift"),
        ),
        # 3. Dicionário e Sugestões de Palavras
        ShortcutEntry(
            keys="Ctrl + Espaço",
            description="Abrir o dicionário de sugestões, autocompletar e substituições de palavras no cursor.",
            category="Dicionário e Sugestões de Palavras",
            binding_markers=("<Control-space>", "<Control-Shift-space>"),
            source_files=("utils/editor_shortcuts.py",),
            keywords=(
                "dicionario",
                "sugestoes",
                "substituicoes",
                "ortografia",
                "corrigir",
                "autocompletar",
                "space",
                "espaco",
            ),
        ),
        ShortcutEntry(
            keys="↑ / ↓ (nas sugestões)",
            description="Navegar para a opção anterior ou seguinte no menu aberto por Ctrl + Espaço.",
            category="Dicionário e Sugestões de Palavras",
            binding_markers=("<Up>", "<Down>", "<Home>", "<End>"),
            source_files=("utils/editor_shortcuts.py",),
            keywords=("seta", "setas", "navegar", "menu", "sugestoes", "dicionario", "up", "down"),
        ),
        ShortcutEntry(
            keys="Enter / Tab (nas sugestões)",
            description="Confirmar e aplicar a sugestão de palavra selecionada no menu do dicionário.",
            category="Dicionário e Sugestões de Palavras",
            binding_markers=("<Return>", "<Tab>"),
            source_files=("utils/editor_shortcuts.py",),
            keywords=("confirmar", "aplicar", "aceitar", "sugestao", "dicionario", "tab", "enter"),
        ),
        # 4. Pesquisa dentro da Nota
        ShortcutEntry(
            keys="Ctrl + F",
            description="Pesquisar palavras ou trechos dentro da nota aberta (barra de busca interna).",
            category="Pesquisa dentro da Nota",
            binding_markers=("<Control-f>", "<Control-F>"),
            source_files=(
                "views/main_window.py",
                "views/diary_view.py",
                "views/notes_view.py",
                "views/components/dialogs.py",
                "views/components/in_note_find_bar.py",
            ),
            keywords=("pesquisar", "buscar", "localizar", "procurar", "find", "nota"),
        ),
        ShortcutEntry(
            keys="F3 / Enter",
            description="Avançar para a próxima ocorrência encontrada na pesquisa dentro da nota.",
            category="Pesquisa dentro da Nota",
            binding_markers=("<F3>", "<Return>"),
            source_files=(
                "views/main_window.py",
                "views/diary_view.py",
                "views/notes_view.py",
                "views/components/dialogs.py",
                "views/components/in_note_find_bar.py",
            ),
            keywords=("proxima", "ocorrencia", "avancar", "pesquisa", "buscar", "f3"),
        ),
        ShortcutEntry(
            keys="Shift + F3 / Shift + Enter",
            description="Voltar para a ocorrência anterior encontrada na pesquisa dentro da nota.",
            category="Pesquisa dentro da Nota",
            binding_markers=("<Shift-F3>", "<Shift-Return>"),
            source_files=(
                "views/main_window.py",
                "views/diary_view.py",
                "views/notes_view.py",
                "views/components/dialogs.py",
                "views/components/in_note_find_bar.py",
            ),
            keywords=("anterior", "voltar", "ocorrencia", "pesquisa", "buscar", "shift"),
        ),
        # 5. Campos de Data (Preenchimento Rápido)
        ShortcutEntry(
            keys="H (em campos de data)",
            description="Preencher automaticamente o campo de data com a data de hoje (DD/MM/AAAA).",
            category="Campos de Data (Preenchimento Rápido)",
            binding_markers=("DATE_QUICK_SHORTCUTS",),
            source_files=("utils/input_masks.py",),
            keywords=("data", "hoje", "atual", "preenchimento", "rapido", "h"),
        ),
        ShortcutEntry(
            keys="A (em campos de data)",
            description="Preencher automaticamente o campo de data com a data de amanhã.",
            category="Campos de Data (Preenchimento Rápido)",
            binding_markers=("DATE_QUICK_SHORTCUTS",),
            source_files=("utils/input_masks.py",),
            keywords=("data", "amanha", "proximo", "dia", "preenchimento", "rapido", "a"),
        ),
        ShortcutEntry(
            keys="O (em campos de data)",
            description="Preencher automaticamente o campo de data com a data de ontem.",
            category="Campos de Data (Preenchimento Rápido)",
            binding_markers=("DATE_QUICK_SHORTCUTS",),
            source_files=("utils/input_masks.py",),
            keywords=("data", "ontem", "anterior", "dia", "preenchimento", "rapido", "o"),
        ),
        ShortcutEntry(
            keys="I (em campos de data)",
            description="Preencher automaticamente com o primeiro dia do mês atual.",
            category="Campos de Data (Preenchimento Rápido)",
            binding_markers=("DATE_QUICK_SHORTCUTS",),
            source_files=("utils/input_masks.py",),
            keywords=("data", "inicio", "primeiro", "mes", "preenchimento", "rapido", "i"),
        ),
        ShortcutEntry(
            keys="F (em campos de data)",
            description="Preencher automaticamente com o último dia do mês atual (respeitando meses de 28/29/30/31 dias e anos bissextos).",
            category="Campos de Data (Preenchimento Rápido)",
            binding_markers=("DATE_QUICK_SHORTCUTS",),
            source_files=("utils/input_masks.py",),
            keywords=("data", "fim", "final", "ultimo", "mes", "bissexto", "preenchimento", "rapido", "f"),
        ),
        ShortcutEntry(
            keys="Q (em campos de data)",
            description="Preencher automaticamente com o primeiro dia do ano atual (01/01).",
            category="Campos de Data (Preenchimento Rápido)",
            binding_markers=("DATE_QUICK_SHORTCUTS",),
            source_files=("utils/input_masks.py",),
            keywords=("data", "inicio", "primeiro", "ano", "01/01", "preenchimento", "rapido", "q"),
        ),
        ShortcutEntry(
            keys="W (em campos de data)",
            description="Preencher automaticamente com o último dia do ano atual (31/12).",
            category="Campos de Data (Preenchimento Rápido)",
            binding_markers=("DATE_QUICK_SHORTCUTS",),
            source_files=("utils/input_masks.py",),
            keywords=("data", "fim", "ultimo", "ano", "31/12", "preenchimento", "rapido", "w"),
        ),
        # 6. Tarefas, Agendamentos e Janelas
        ShortcutEntry(
            keys="Ctrl + Enter",
            description="Registrar rapidamente uma nova atualização no campo de andamento dos Detalhes da Tarefa.",
            category="Tarefas, Agendamentos e Janelas",
            binding_markers=("<Control-Return>",),
            source_files=("views/components/task_dialogs.py",),
            keywords=("tarefa", "andamento", "atualizacao", "registrar", "agendamento", "return"),
        ),
        ShortcutEntry(
            keys="Enter",
            description="Confirmar pesquisa avançada, login, formulários/modais ou data digitada no calendário.",
            category="Tarefas, Agendamentos e Janelas",
            binding_markers=("<Return>",),
            source_files=(
                "views/search_view.py",
                "views/login_view.py",
                "views/schedules_view.py",
                "views/components/calendar_widget.py",
            ),
            keywords=("confirmar", "enviar", "entrar", "pesquisar", "calendario", "return"),
        ),
        ShortcutEntry(
            keys="Esc",
            description="Fechar a barra de pesquisa na nota, menus de sugestões, janelas informativas/leitura ou cancelar edição de data.",
            category="Tarefas, Agendamentos e Janelas",
            binding_markers=("<Escape>",),
            source_files=(
                "views/main_window.py",
                "views/components/in_note_find_bar.py",
                "views/components/dialogs.py",
                "views/components/changelog_dialog.py",
                "views/components/shortcuts_dialog.py",
                "views/components/note_images.py",
                "views/components/task_dialogs.py",
                "views/components/calendar_widget.py",
                "utils/editor_shortcuts.py",
            ),
            keywords=("fechar", "cancelar", "sair", "escape", "janela", "modal", "popup"),
        ),
    ]


_SHORTCUT_REGISTRY: List[ShortcutEntry] = _default_shortcuts()


def register_shortcut(entry: ShortcutEntry) -> None:
    """
    Registra um novo atalho no catálogo central (evitando duplicidade por keys + category).
    Permite manter a janela de Atalhos automaticamente atualizada quando novos módulos
    registrarem seus atalhos.
    """
    key_norm = normalize_text(entry.keys)
    cat_norm = normalize_text(entry.category)
    for idx, existing in enumerate(_SHORTCUT_REGISTRY):
        if normalize_text(existing.keys) == key_norm and normalize_text(existing.category) == cat_norm:
            _SHORTCUT_REGISTRY[idx] = entry
            return
    _SHORTCUT_REGISTRY.append(entry)


def get_registered_shortcuts() -> List[ShortcutEntry]:
    """Retorna uma cópia ordenada de todos os atalhos registrados no sistema."""
    return list(_SHORTCUT_REGISTRY)


def get_category_icon(category: str) -> str:
    """Retorna o ícone associado a uma categoria de atalhos."""
    for name, icon in CATEGORY_META:
        if name == category:
            return icon
    return "⌨️"


def _compact_keys_text(text: str) -> str:
    """Normaliza combinações de teclas ignorando espaços extras ao redor de '+' e '/'."""
    norm = normalize_text(text)
    norm = re.sub(r"\s*\+\s*", "+", norm)
    norm = re.sub(r"\s*/\s*", "/", norm)
    return norm


def filter_shortcuts(
    query: str,
    shortcuts: Optional[List[ShortcutEntry]] = None,
) -> List[ShortcutEntry]:
    """
    Filtra os atalhos por nome da funcionalidade, categoria, palavras-chave ou combinação de teclas.
    A busca é insensível a maiúsculas, acentos e espaços ao redor do sinal '+'.
    """
    items = list(_SHORTCUT_REGISTRY) if shortcuts is None else list(shortcuts)
    raw = (query or "").strip()
    if not raw:
        return items

    norm_query = normalize_text(raw)
    compact_query = _compact_keys_text(raw)
    alnum_query = re.sub(r"[^a-z0-9]+", "", norm_query)
    # Quebra termos por espaços ou '+' para aceitar tanto "ctrl f" quanto "ctrl+f" ou "salvar nota"
    terms = [t for t in re.split(r"[\s+]+", norm_query) if t]

    matched: List[ShortcutEntry] = []
    for entry in items:
        keys_norm = normalize_text(entry.keys)
        keys_compact = _compact_keys_text(entry.keys)
        keys_alnum = re.sub(r"[^a-z0-9]+", "", keys_norm)
        searchable = " ".join(
            [
                keys_norm,
                keys_compact,
                normalize_text(entry.description),
                normalize_text(entry.category),
                " ".join(normalize_text(k) for k in entry.keywords),
            ]
        )

        # 1. Correspondência direta na frase completa ou forma compacta de teclas (ex.: "ctrl+f", "ctrl+espaco")
        if (
            norm_query in searchable
            or (compact_query and compact_query in keys_compact)
            or (len(alnum_query) >= 2 and alnum_query in keys_alnum)
        ):
            matched.append(entry)
            continue

        # 2. Correspondência por múltiplos termos (todos os termos presentes)
        if terms and all(term in searchable for term in terms):
            matched.append(entry)

    return matched


def group_shortcuts_by_category(
    shortcuts: Optional[List[ShortcutEntry]] = None,
) -> List[Tuple[str, str, List[ShortcutEntry]]]:
    """
    Agrupa atalhos preservando a ordem oficial das categorias.
    Retorna lista de tuplas `(categoria, icone, [ShortcutEntry, ...])`.
    """
    items = get_registered_shortcuts() if shortcuts is None else list(shortcuts)
    buckets: Dict[str, List[ShortcutEntry]] = {}
    for entry in items:
        buckets.setdefault(entry.category, []).append(entry)

    ordered: List[Tuple[str, str, List[ShortcutEntry]]] = []
    seen = set()
    for cat_name, icon in CATEGORY_META:
        if cat_name in buckets:
            ordered.append((cat_name, icon, buckets[cat_name]))
            seen.add(cat_name)

    # Inclui eventuais categorias personalizadas registradas dinamicamente
    for cat_name, cat_items in buckets.items():
        if cat_name not in seen:
            ordered.append((cat_name, get_category_icon(cat_name), cat_items))

    return ordered
