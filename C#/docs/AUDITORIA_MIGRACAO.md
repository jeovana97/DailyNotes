# Auditoria Comparativa Python → C# e Validação de Migração — Anotações Inteligente

**Data da Auditoria:** 25/12/2026  
**Versão Python (Legado):** `1.12.0` (`python/`)  
**Versão C# (Oficial de Produção):** **Anotações Inteligente `2.0.0`** (`C#/`)

---

## 1. Matriz Comparativa de Funcionalidades

| Categoria | Funcionalidade | Python (`1.12.0`) | C# (`2.0.0`) | Verificação Funcional e Persistência |
|---|---|---:|---:|---|
| **Anotações** | Criar, editar e excluir (Diário e Notas) | ✅ | ✅ | Persistência SQLite + `content_normalized` + triggers FTS5 |
| **Anotações** | Pastas e subpastas ilimitadas (ID estrito) | ✅ | ✅ | `NoteService` / `NoteRepository` com proteção contra ciclos |
| **Anotações** | Arrastar e soltar (Drag & Drop) notas entre pastas | ❌ | ✅ | `MoveNoteOnlyAsync` preserva ID, conteúdo, imagens e vínculos |
| **Anotações** | Pesquisa simples (árvore por título + `Ctrl+F`) | ✅ | ✅ | Busca debounced em memória na árvore + `InNoteSearchEngine` com `F3`/`Shift+F3` |
| **Anotações** | Pesquisa avançada (AND, OR, `%`, frase, `-`, pasta, datas) | Parcial (termo único) | ✅ | `SearchQueryParser` + SQLite FTS5 Trigram + fallback seguro |
| **Anotações** | Histórico de alterações (Undo/Redo + Calendário + Tarefas) | ✅ | ✅ | `EditorHistoryStack` (120 estados), `HistoryView` e `historico_tarefas` append-only |
| **Anotações** | Última anotação / Navegação entre notas existentes | ✅ | ✅ | Botões `⏮`/`⏭` no Diário, card "Última importação" e "Último andamento" |
| **Anotações** | Importação TXT / DOCX / DOC / RTF / SQL / XML / BAT | ✅ | ✅ | `DocumentReader` offline + `ImportService` + `import_history` |
| **Anotações** | Atalhos de teclado + janela pesquisável | ✅ | ✅ | 30 atalhos (`Ctrl+B/I/U/S/Z/Y/F/Space`, `F3`, `F5`, atalhos de data `H/A/O/I/F/Q/W`) |
| **Anotações** | Imagens inline: inserção, arraste interno, zoom e propriedades | Parcial (sem propriedades) | ✅ | Deduplicação SHA-256, `ImageViewerDialog`, `ImagePropertiesDialog`, clipboard Word/HTML |
| **Formatação** | Negrito, itálico, sublinhado e tachado | ✅ | ✅ | `RichFormattingCodec` 100% compatível com `formatting_json` |
| **Formatação** | Tipos e tamanhos de fonte | ✅ | ✅ | Fonte/tamanho base e por trecho (`family:`, `size:`) |
| **Formatação** | Cores no texto | ❌ (só sintaxe SQL/XML) | ✅ | Paleta rápida + cor automática + `ColorPickerDialog` (`color:#RRGGBB` em `spans`) |
| **Formatação** | Listas numeradas e com marcadores multiníveis | ✅ | ✅ | `MultilevelListEngine` (6 níveis, renumeração automática) |
| **Formatação** | Recuos (listas e parágrafos comuns) | Parcial (só listas) | ✅ | `Tab`/`Shift+Tab` em listas + recuo persistido de parágrafos (`indents` 0..6) |
| **Formatação** | Espaçamento entre linhas | ❌ | ✅ | Simples, 1,15, 1,5, Duplo, 2,5, Triplo e Personalizado (`line_spacings`) |
| **Formatação** | Formatador SQL Oracle + XML + Corretor Ortográfico Windows | ✅ | ✅ | `OracleSqlFormatter`, `XmlSqlSyntaxHighlighter`, `WindowsSpellCheckService` + `custom_dictionary` |
| **Agendamentos & Tarefas** | CRUD, andamento append-only, prazo, status e histórico | ✅ | ✅ | `TaskService`, `TaskRepository` (CTEs), `TaskDetailDialog`, `TaskHistoryDialog` |
| **Agendamentos & Tarefas** | Ocultar tarefas concluídas ao abrir a tela | ❌ | ✅ | Aba padrão `Em aberto` ao abrir; `Concluídas`, `Canceladas` e `Todas` a 1 clique |
| **Agendamentos & Tarefas** | Lembretes (4 tipos) + Windows Toast + Protocolo URL | ✅ | ✅ | `TaskReminderService` + `WindowsToastNotificationService` + Named Pipe IPC |
| **Calendário** | Visão unificada (Notas + Agendamentos + Tarefas) + navegação | ✅ | ✅ | `CalendarService` + `HistoryView` (grade 7x6, filtros, salto por data, preview rico) |
| **Configurações** | 11 temas, 7 cores WCAG, 3 fontes, foto perfil, menu recolhido | ✅ | ✅ | `ThemeManager` instantâneo (sem recriar janela), persistido em `CONFIGURACOES` |
| **Segurança** | Login, Argon2id/PBKDF2, DPAPI, CPF HMAC, recuperação 3 etapas | ✅ | ✅ | 100% interoperável com hashes/credenciais existentes do banco Python |
| **Backup** | Backup WAL-safe, incremental de imagens, 7 dias e restauração | ✅ | ✅ | `BackupService` (Online Backup API + `.backup_manifest.json` + `.safety_3.bak`) |
| **Produção** | Pasta de dados independente do executável + Self-contained | Parcial (pasta local) | ✅ | `%LOCALAPPDATA%\DiarioAnotacoes\` + publish `win-x64` self-contained |

---

## 2. Banco de Dados e Compatibilidade

- **Schema 100% preservado**: todas as **16 tabelas físicas**, **3 tabelas virtuais FTS5** (`diaries_fts`, `diaries_fts_trigram`, `notes_fts_trigram`), **28 índices** e **11 triggers** do banco original foram mantidos sem alterações destrutivas.
- **Extensões 100% retrocompatíveis em `formatting_json`**:
  - `line_spacings`: espaçamento entre linhas por parágrafo (omitido quando padrão `1,0`).
  - `indents`: nível de recuo por parágrafo comum (omitido quando nível `0`).
  - `spans` com tag `color:#RRGGBB`: cor explícita do texto.
  - Metadados opcionais em `images` (`width`, `height`, `align`, `show_caption`, `show_border`, `keep_aspect_ratio`).
- **Migração de Dados de Produção (Executada e Auditada em 25/12/2026)**:
  - **Origem (somente leitura, preservada)**: instalação anterior em Python (`data\diario.db` + `images\`).
  - **Backup pré-migração imutável validado**: salvo localmente em `backups\` (`PRAGMA integrity_check = ok`, `PRAGMA foreign_key_check = 0`, 100% das imagens verificadas por SHA-256).
  - **Destino oficial de produção independente do executável**: `%LOCALAPPDATA%\DiarioAnotacoes\` (`data\diario.db`, `images\`, `logs\`).
  - **Validação**: 16/16 tabelas auditadas com paridade completa, índices FTS5 Trigram sincronizados e 100% das imagens íntegras.
  - **Publicação oficial (Release, self-contained `win-x64`)**: `C#\publish\Windows\AnotacoesInteligente.exe` + `C#\publish\AnotacoesInteligente-v2.0.0-win-x64.zip` (**v2.0.0**).
