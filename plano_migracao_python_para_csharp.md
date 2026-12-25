# Análise Técnica e Planejamento da Migração — Anotações Inteligente (Python → C# / .NET 10 / WPF)

> [!IMPORTANT]
> **Status:** Somente análise e planejamento técnico. **Nenhum arquivo do projeto Python original, banco SQLite ou pasta `D:\Projetos\DailyNotes\C#` foi criado ou modificado.** A implementação só será iniciada após sua revisão e aprovação deste plano.

---

## Sumário Executivo

O aplicativo **Anotações Inteligente** (versão atual `1.12.0`, [VERSION](file:///d:/Projetos/DailyNotes/python/VERSION)) é uma suíte desktop Windows madura composta por **99 arquivos Python (53.299 linhas de código)**, sendo **44.403 linhas de produção** e **8.896 linhas de testes automatizados (27 arquivos)**. Ele opera sobre uma base SQLite real de **29,37 MB** ([diario.db](file:///d:/Projetos/DailyNotes/python/data/diario.db)) com quase **7 anos de histórico** (`1.337` registros de diário, `234` notas em `34` pastas — com notas chegando a `229.905` caracteres — `1.035` registros de importação e `5` imagens externas vinculadas).

O ambiente Windows atual já possui o **`.NET 10 SDK` (`10.0.400-preview`)** e o runtime **`Microsoft.WindowsDesktop.App 10.0.9`** instalados, permitindo construir diretamente sobre **.NET 10 LTS** e **WPF**.

---

## 1. Relatório de Análise do Projeto Python Atual

### 1.1 Inventário de Código e Dimensão do Projeto

| Camada Python | Arquivos `.py` | Linhas de Código | Responsabilidade Principal |
|---|---:|---:|---|
| `database/` | 4 | 904 | Conexão SQLite, DDL, índices, triggers, FTS5, migrações |
| `models/` | 6 | 497 | Dataclasses (`User`, `DiaryEntry`, `NoteFolder`, `NoteItem`, `Schedule`, `Task`, `TaskHistoryEntry`, `TaskReminder`) |
| `services/` | 16 | 8.362 | 15 serviços de regra de negócio, autenticação, backup, busca, ortografia, lembretes, update |
| `utils/` | 17 | 10.614 | Editor rico, formatador SQL Oracle (2.127 linhas), highlighter XML/SQL, listas multiníveis, clipboard multi-formato, leitor `.doc`/`.docx`/RTF/OLE2, temas, máscaras, notificações Toast |
| `views/` + `components/` | 23 | 23.083 | `MainWindow` + 10 telas + 10 componentes/diálogos especializados |
| `tests/` | 27 | 8.896 | Testes unitários, integração, regressão e benchmarks de performance |
| Raiz (`main.py`, `config.py`, `installer_wizard.py`, etc.) | 6 | 943 | Bootstrap, single-instance mutex, protocolo `dailynotes://`, build PyInstaller e instalador Windows |
| **Total** | **99** | **53.299** | — |

### 1.2 Bibliotecas e Dependências Atuais

Definidas em [requirements.txt](file:///d:/Projetos/DailyNotes/python/requirements.txt) e APIs nativas consumidas via `ctypes`/`winreg`/subprocesso:

| Dependência / API | Uso no Projeto Python | Substituição Equivalente em C# / .NET 10 |
|---|---|---|
| `customtkinter>=6.0.0` + `tkinter` | Interface gráfica, widgets e `tk.Text` | **WPF nativo (.NET 10)** + `ResourceDictionary` dinâmico |
| `Pillow>=10.0.0` | Validação de imagens, miniaturas, recorte circular EXIF do avatar, conversão BMP/PNG | `System.Windows.Media.Imaging` (WIC nativo WPF) / `SixLabors.ImageSharp` (se necessário para EXIF/avatar) |
| `argon2-cffi>=23.1.0` | Hash de senhas e CPF (`Argon2id`, `m=65536, t=2, p=1`, 32B) | **`Isopoh.Cryptography.Argon2`** (100% compatível com formato PHC `$argon2id$v=19$...`) |
| `hashlib.pbkdf2_hmac` (fallback) | Fallback `pbkdf2$sha256$100000$...` e `HMAC-SHA256` do CPF | `Rfc2898DeriveBytes.Pbkdf2` + `HMACSHA256` (nativo .NET) |
| `ctypes` → `crypt32.dll` (DPAPI) | Proteção de senha memorizada (`dpapi:...`) | `System.Security.Cryptography.ProtectedData` (nativo Windows) |
| `sqlite3` (FTS5 + trigram) | Banco relacional + busca textual instantânea | **`Microsoft.Data.Sqlite`** (`SQLitePCLRaw.bundle_e_sqlite3` com FTS5 trigram) + **Dapper** |
| `comtypes>=1.4.0` | Windows Spell Checking API (`ISpellChecker`) e Word COM para `.doc` | Interop COM nativo C# (`[ComImport]`) para `ISpellChecker` e automação Word opcional |
| `darkdetect>=0.8.0` | Detecção de tema claro/escuro do SO | Registro do Windows / `SystemParameters` |
| `powershell.exe` + WinRT XML | Envio de notificações Toast do Windows | **`Microsoft.Toolkit.Uwp.Notifications`** (WinRT in-process, sem subprocesso) |
| `winreg` + `shell32` + `kernel32` | `AppUserModelID`, protocolo `dailynotes://`, Mutex single-instance | `Microsoft.Win32.Registry`, P/Invoke mínimo e `System.Threading.Mutex` + `NamedPipeServerStream` |
| `pyinstaller>=6.0.0` + `installer_wizard.py` | Empacotamento `.exe` portátil e Setup Wizard | `dotnet publish` (self-contained / single-file ou framework-dependent) + instalador dedicado (Inno Setup / Velopack / WiX) |

### 1.3 Localização de Dados, Imagens, Logs e Backups

Conforme [config.py](file:///d:/Projetos/DailyNotes/python/config.py) e [image_service.py](file:///d:/Projetos/DailyNotes/python/services/image_service.py):

- **Diretório de dados (`DATA_DIR`)**: `<BASE_DIR>\data` (em ambiente gravável) com fallback automático para `%LOCALAPPDATA%\DiarioAnotacoes\data` quando instalado em pastas protegidas (ex.: `C:\Program Files\...`).
  - Banco SQLite: `data\diario.db`
  - Log da aplicação: `data\app.log`
  - Ação pendente de Toast (IPC): `data\pending_toast_action.json`
  - Cópia preventiva pré-restauração: `data\diario.db.safety_3.bak`
- **Diretório de imagens (`IMAGES_DIR`)**: `<BASE_DIR>\images` (separado de `data/`, fallback `%LOCALAPPDATA%\DiarioAnotacoes\images`).
  - Organização física: `images\YYYY\MM\<sha256_24chars>.<ext>` (ou 64 chars se houver colisão de prefixo).
  - No banco SQLite são armazenados **apenas caminhos relativos POSIX** (`images/2026/12/f3c726d3e69c603cdeda5230.png`), garantindo portabilidade total entre máquinas e pastas.
- **Foto de perfil**: armazenada apenas como **caminho de arquivo** em `CONFIGURACOES.FOTO_PERFIL` (sem duplicar o arquivo), validando `.jpg`/`.jpeg`/`.png`.
- **Backups (`<pasta_destino>`)**:
  - Arquivos `.db`: `backup_diario_auto_YYYYMMDD_HHMMSS.db` (ou nome escolhido no backup manual).
  - Pasta espelho de imagens ao lado do `.db`: `<pasta_destino>\images\YYYY\MM\...` + manifesto `<pasta_destino>\images\.backup_manifest.json`.

### 1.4 Funcionamento Exato do Backup Incremental e Restauração

Implementado em [backup_service.py](file:///d:/Projetos/DailyNotes/python/services/backup_service.py) em **4 fases atômicas**:

1. **Fase 1 — Snapshot SQLite online**: utiliza a SQLite Online Backup API (`conn.backup`) para gravar `<dest>.tmp.<pid>.<tid>` e coleta 100% das imagens referenciadas a partir desse snapshot (união de `note_images JOIN note_image_links` + parsing de `"images"` em `diaries.formatting_json` e `notes.formatting_json`).
2. **Fase 2 — Staging aditivo incremental de imagens**: lê `.backup_manifest.json`. Para cada imagem do snapshot:
   - Ausente no destino → cópia atômica (`.tmp` → `replace`) + SHA-256.
   - Presente no destino → **fast-path O(1)** se `size`, `mtime_ns` e `sha256` do manifesto conferem (pula sem ler bytes); se diferir mas tamanho igual, compara SHA-256 e só recopia se divergente. **Nada é excluído nesta fase.**
3. **Fase 3 — Verificação e Commit atômico**: valida existência e tamanho de todas as imagens esperadas, promove o `.db` via substituição atômica (`os.replace`) e grava `.backup_manifest.json` (`version: 1`, `completed: true`, `backup_file`, `updated_at`, `files`).
4. **Fase 4 — Poda pós-commit**: somente após o commit bem-sucedido, remove da pasta `images/` do backup os arquivos ausentes no snapshot e limpa subpastas vazias.
- **Agendamento e retenção**: monitorado a cada 15s (tabela singleton `backup_settings`), suporta data + hora (`HH:MM`), repetição diária e **retenção semanal de 7 dias** (máximo 1 arquivo `backup_diario*.db` por dia nos últimos 7 dias).
- **Restauração segura**: valida tabelas obrigatórias (`users`, `diaries`), pré-verifica presença de 100% das imagens do backup antes de tocar no banco atual, cria cópia preventiva (`.safety_3.bak`), restaura imagens atomicamente, restaura o `.db` via Online Backup API, reexecuta migrações (`init_db`), reconstrói vínculos de imagens (`rebuild_all_links_from_notes`), remove órfãs locais e valida integridade final.

### 1.5 Telas e Relacionamentos (Fluxo de Navegação)

```mermaid
flowchart TD
    Boot["main.py (Mutex + Protocolo dailynotes:// + init_db)"] --> MW["MainWindow (Shell + Sidebar Recolhível + Cache de 8 Telas)"]
    MW --> Login["LoginView (Setup Admin / Login / Autocadastro / Recuperação CPF)"]
    Login -->|"Login OK"| Shell["Área Principal (Sidebar + Content)"]

    Shell --> Diary["DiaryView (Diário do Dia)"]
    Shell --> Notes["NotesView (Notas & Pastas)"]
    Shell --> Sched["SchedulesView (Agendamentos & Tarefas)"]
    Shell --> Search["SearchView (Pesquisa Avançada)"]
    Shell --> Hist["HistoryView (Histórico & Calendário)"]
    Shell --> Imp["ImportView (Importação Multi-formato)"]
    Shell --> Sett["SettingsView (6 Abas Lazy + Preview Ao Vivo)"]
    Shell --> Users["UsersView (Gestão de Usuários - Admin)"]

    Shell --> DlgAccount["Modais de Conta (RegisterCpf / SelfPasswordChange / SwitchUser)"]
    Shell --> DlgInfo["Modais de Rodapé (ShortcutsDialog / WhatsNewDialog / UpdateAvailableDialog)"]

    Diary -->|"Buscar / Histórico / Importar"| Search
    Diary --> Hist
    Diary --> Imp
    Diary --> ImgView["ImageViewerDialog (Zoom/Exportar)"]

    Notes --> NoteModals["Modais Pasta/Nota (FolderDialog / MoveNote / SelectImportFolder / IgnoreSearchScope)"]
    Notes --> ImgView

    Sched --> TaskModals["TaskFormDialog / TaskDetailDialog / TaskHistoryDialog (Readonly)"]
    Search --> Readers["DiaryNoteReaderDialog / FolderNoteReaderDialog (Iniciam Somente Leitura)"]
    Readers -->|"Abrir no Diário / Notas"| Diary
    Readers --> Notes

    Hist --> CalWidget["CalendarWidget (Grade Mensal)"]
    Hist --> Readers
    Hist --> TaskModals
    Hist --> CalModals["ScheduleDetailDialog / DayEventsDialog (+N mais)"]

    Imp --> NoteModals
    Imp -->|"Abrir Último Importado"| Notes
    Sett --> BkpEmbedded["BackupView (Embutida: Backup/Restore/Export + Dicionário)"]
    Users --> UserModals["UserModalDialog / ResetPasswordDialog"]
```

### 1.6 Problemas Conhecidos de Desempenho Diagnosticados no Python

A análise do código, do [CHANGELOG.md](file:///d:/Projetos/DailyNotes/python/CHANGELOG.md) e dos testes de performance revelou **gargalos estruturais** que a reconstrução em C#/WPF eliminará pela raiz:

1. **Ausência de virtualização de UI em listas/árvores**: embora parte das telas tenha migrado para widgets `tk.Frame` mais leves e renderização em lotes de 6, todos os itens ficam instanciados simultaneamente na árvore visual (`SearchView`, `SchedulesView`, `HistoryView`, `NotesView`, `BackupView` dicionário). Em `SchedulesView`, cada card ainda cria um `CTkOptionMenu` pesado.
2. **Operações pesadas síncronas na UI Thread**:
   - Backup automático (timer de 15s), backup manual, restauração e exportação em lote rodam **na UI thread**, congelando a janela durante cópias e SHA-256.
   - Poller de lembretes (a cada 25s) consulta o SQLite e dispara notificações na UI thread.
   - `ImportView` lê arquivos (inclusive abrindo `WINWORD.EXE` via COM para cada `.doc`!) sincronamente na UI thread.
   - `InlineImageCard` e `ImageViewerDialog` decodificam e redimensionam imagens com Pillow (`LANCZOS`) sincronamente na UI thread (sem cache de thumbnails e sem debounce no resize).
3. **Gargalos específicos em telas e editores**:
   - **`NotesView`**: pesquisa por nome executa query SQLite e destrói/recria toda a árvore a cada `<KeyRelease>` (sem debounce); **cada autosave de 5s destrói e recria toda a árvore**; `_on_field_modified` executa `get()`, `rich_text.serialize()` e contagem sincronamente a cada tecla!
   - **Autosave do Diário e Notas**: cada salvamento abre múltiplas conexões, **re-executa DDL/triggers no construtor do `ImageService`** e dispara `cleanup_unlinked_images()` que faz **full scan de `diaries`/`notes` + `os.walk()` completo da pasta `images/` em disco**.
   - **`CalendarWidget`**: destrói/recria todas as 35–42 células ao clicar em um dia e renderiza **duas vezes** a cada mudança de mês.
   - **Troca de tema/fonte**: exige destruir e reconstruir toda a `MainWindow` e limpar todo o cache de telas porque o CustomTkinter não propaga tokens dinamicamente.
   - **Notificações Toast via subprocesso `powershell.exe`**: latência de 500 ms a 2 s e pico de CPU por aviso.
4. **Gargalos de SQLite e serviços**:
   - Conexão aberta/fechada por método com re-registro de UDFs Python (`remove_accents`/`lower_no_accents`) e execução recorrente de `PRAGMA table_info`/DDL em chamadas de runtime (`AuthenticationService`, `ImageService`, `NoteService`, `ImportService`, `SettingsService`, `SpellCheckService`).
   - **Subqueries correlacionadas pesadas**: `CalendarService` executa 5 subqueries correlacionadas por tarefa e filtro não-SARGable (`COALESCE(NULLIF(due_date,''), NULLIF(start_date,''))`); `TaskService` executa 4 subqueries correlacionadas por tarefa.
   - **Tabela FTS5 duplicada sem uso**: `diaries_fts` é mantida por 3 triggers em todo `INSERT`/`UPDATE`/`DELETE` de diário, mas **nenhuma consulta a utiliza** (todas usam `diaries_fts_trigram`).
   - **Notas muito grandes (`229.905` caracteres reais no banco)**: `Ctrl+F` (`_normalize_with_map`) percorre caractere-a-caractere em Python puro a cada busca; Undo/Redo clona 100% do texto, JSON e sintaxe até 120× e recarrega imagens do disco.
5. **Pequenos bugs identificados no código Python (que serão corrigidos na reconstrução)**:
   - `DiaryView.pause_background_tasks` e `SchedulesView.refresh_theme` estão definidos em duplicidade (a 2ª definição sobrescreve a 1ª).
   - `SearchView.on_view_activated` atualiza `users_map`, mas `execute_search` lê `users_list` (potencial desatualização).
   - `"record"` em minúsculas no conjunto `SQL_KEYWORDS` de `syntax_highlighter.py` (nunca destacado).
   - `WindowsSpellCheckService`: thread worker sem encerramento limpo (`CoUninitialize`) e mutação de `_custom_words`/`_ignored_words` sem lock.
   - `delete_user()` não limpa arquivos físicos de imagens órfãs em disco.

---

## 2. Mapeamento Completo das Funcionalidades Existentes

| Módulo | Funcionalidades e Regras de Negócio a Preservar 100% |
|---|---|
| **1. Autenticação, Segurança & Usuários** | Setup inicial do 1º Admin; Login com "Salvar usuário e senha" (**Windows DPAPI** compatível); Autocadastro de usuário comum; Gestão de usuários (Admin: criar, editar permissões, `can_view_all_diaries`, ativar/desativar, redefinir senha, excluir com proteção contra auto-exclusão e último admin); Troca rápida de usuário e troca da própria senha; CPF obrigatório para Admin e opcional para usuário comum (validação módulo 11, máscara `000.000.000-00`, **nunca em texto puro**: `HMAC-SHA256` p/ unicidade + `Argon2id` p/ verificação + 2 últimos dígitos); Recuperação "Esqueci minha senha" em 3 etapas com anti-enumeração, anti-timing, chave legada `111.111.111-11` (força cadastro de CPF real), bloqueio progressivo (5 user / 8 global, janela 15 min, backoff 5→10→20→30 min) e token efêmero 5 min. |
| **2. Diário do Dia** | 1 entrada única por `(user_id, entry_date)`; Navegação `◀ Anterior`, `📅 Hoje`, `Próximo ▶` e seletor de usuário (se autorizado); Autosave (5s) + `Ctrl+S` + indicador salvo/não salvo; Exportar TXT (`DD MM AAAA.txt`) e Imprimir; Preservação de alterações não salvas ao navegar entre telas + diálogo 3 vias ao sair/fechar. |
| **3. Editor Rico Avançado (Diário, Notas e Leitores)** | Fonte/tamanho por trecho + `B` (`Ctrl+B`), `I` (`Ctrl+I`), `U` (`Ctrl+U`), `S` (riscado) persistidos em `formatting_json`; **Listas multiníveis** (6 níveis numerados `1.1.1.` e marcadores `• ◦ ▪ ▫`, `Tab`, `Shift+Tab`, `Enter`, `Shift+Enter`, `Backspace`, renumeração automática preservando parágrafos intermediários e reiniciando só em `---`/`===`/`___`); `MAIÚSCULO` / `minúsculo`; **Formatador XML** + cores; **Formatador SQL Oracle completo** (lexer Q-quotes, hints `/*+*/`, `(+)`, DBLinks, bind vars, River Alignment 6 colunas, subqueries, CTEs, DML, MERGE, proteção PL/SQL, detecção seletiva em texto misto, fonte `Consolas` persistente, auto-indentação no `Enter`) + cores; **Imagens inline** (arquivo/print/colagem, deduplicação SHA-256, `images/YYYY/MM/`, visualização com zoom, exportação, exclusão); **Clipboard multi-formato** (`RTF` + `HTML Format` Base64 + `CF_UNICODETEXT` + `CF_DIB` + `PNG`) compatível com Word e navegadores; **Undo/Redo unificado** (`Ctrl+Z`/`Ctrl+Y`); **`Ctrl+F` interno** (sem acentos, contador, `Enter`/`F3`/`Shift+F3`/`Esc`); **`F5`** (insere `DD/MM/AAAA HH:MM`); **Corretor ortográfico nativo Windows (`ISpellChecker` pt-BR)** + menu contexto + dicionário customizado SQLite; **`Ctrl+Space`** (popup de sugestões: ortografia + dicionário + palavras da nota + completação de frases). |
| **4. Notas & Pastas** | Pastas e subpastas ilimitadas com **identificação estrita por ID** (permite homônimos em ramos distintos, proteção contra ciclos); Flag **`🚫 Ignorar na Pesquisa`** por pasta (opção só pasta ou pasta+subpastas); Busca instantânea por título na árvore; Criar/renomear/mover/excluir pastas e notas (combos, modais e submenus cascata); Importar direto para pasta; Exportar (`TXT`/`XML`/`BAT`/`SQL`); Editor rico completo idêntico ao Diário. |
| **5. Agendamentos & Tarefas** | Cadastro completo (Título, Descrição, Data início/prevista, Hora opcional, Prioridade 4 níveis, Status 4 níveis, Categoria, Lembretes); Máscaras `DD/MM/AAAA` e `HH:MM` + atalhos de data (`H/A/O/I/F/Q/W`); **5 KPIs clicáveis** e **8 abas** com contadores; Pesquisa por título/descrição/categoria/histórico + filtros + 4 ordenações; Banner "Foco do Dia" e grid em 100% da largura com **última anotação completa**; **Histórico cronológico append-only imutável** (`📜 Histórico` estritamente somente leitura com cópia individual e `Copiar Tudo`, `Ctrl+Enter` para registrar andamento); **4 tipos de lembretes** (`custom` com recorrência, `due_day`, `advance`, `overdue` anti-repetição diária) + **Windows Toast Notifications** com botões `Abrir` e `Adiar 10 min` via protocolo `dailynotes://`; Migração idempotente de `schedules` legados. |
| **6. Pesquisa Avançada** | Busca unificada FTS5 trigram + confirmação `instr()` (insensível a caixa e acentos) em **Diário**, **Pastas & Arquivos** ou **Ambos**; Respeito automático a pastas `ignore_in_search`; Filtros por escopo, data inicial/final/exata, ordenação e usuário (se autorizado); Paginação e navegação `◀ Anterior`/`Próximo ▶`; Abertura **sempre em modo `🔒 Somente Leitura`** com termos destacados, `F3`/`Shift+F3`, `Ctrl+F` e botão `✏️ Editar Nota`; Exportação CSV (`UTF-8 BOM`, delimitador `;` Excel PT-BR). |
| **7. Histórico & Calendário Unificado** | Grade mensal exibindo **Notas do Diário**, **Agendamentos** e **Tarefas/Lembretes** juntos com ícones/cores por tipo; Filtros rápidos (*Todos*, *Notas*, *Agendamentos*, *Tarefas*); Salto direto digitando data/mês/ano; Até 3 chips representativos por dia + modal `+N mais`; Painel lateral alternando Resumo do Mês e Visão do Dia (com preview rico + imagens inline); Abertura direta dos detalhes e sincronização automática após mutações; Integração completa com os 11 temas. |
| **8. Importação Multi-Formato** | Importação de arquivos individuais ou pastas completas em `.txt`, `.doc`, `.docx` (OOXML, RTF, Word 2003 XML, HTML/MHTML, OLE2 Word 97–2003 via COM ou parser nativo offline), `.sql`, `.xml`, `.bat` com detecção automática de encoding; Escolha/criação de pasta na hora; Resolução de conflitos (`Ignorar`, `Mesclar`, `Substituir`); Histórico (`import_history`) com card do último arquivo importado e atalho para abrir. |
| **9. Configurações, Personalização & Backup** | 6 categorias: **11 temas oficiais** + **7 cores personalizáveis** com validação WCAG de contraste + **3 grupos de tipografia** (Geral, Anotações, Menus) + **Foto de perfil** circular com fallback de iniciais + **Pré-visualização ao vivo** (Pré-visualizar, Aplicar, Salvar, Restaurar Padrão sem apagar dados, Cancelar); **Backup manual/automático** com retenção semanal de 7 dias e imagens incrementais em 2 fases; **Restauração segura**; **Exportação em lote TXT**; **Dicionário ortográfico personalizado**. |
| **10. Recursos de Sistema** | Sidebar recolhível persistente por usuário (`MENU_RECOLHIDO`); **Badge `🧪 Base de Testes`** exclusivo em modo dev; **Janela de Atalhos pesquisável** (30 atalhos com keycaps); **Novidades Offline** (`CHANGELOG.md`); **Auto-verificação de atualizações** via GitHub Releases; Instância única (Mutex) + protocolo `dailynotes://`. |

---

## 3. Mapeamento Completo do Banco SQLite (`diario.db`)

### 3.1 Retrato do Banco de Dados Real (Inspecionado em Modo Somente Leitura `mode=ro&immutable=1`)

- **Arquivo:** [diario.db](file:///d:/Projetos/DailyNotes/python/data/diario.db) — **29,37 MB** (`7.170` páginas × `4.096` bytes), `UTF-8`, `PRAGMA integrity_check = ok`, SQLite `3.50.4`.
- **Volume atual de dados:**

| Tabela | Registros Reais | Observações Críticas |
|---|---:|---|
| `users` | 2 | Ambos com `password_hash` em `$argon2id$v=19$...`; 1 com `cpf_hash` em `$argon2id$v=19$...`, 1 `NULL` |
| `diaries` | 1.337 | Intervalo `2020-01-26` a `2026-12-14`; média `1.967` chars, máximo `24.889` chars; `4` com `formatting_json` |
| `notes` | 234 | Média `2.287` chars, **máximo `229.905` chars (~230 KB)**; `198` com `formatting_json` |
| `note_folders` | 34 | Hierarquia via `parent_id` + flag `ignore_in_search` |
| `note_images` | 5 | `835.209` bytes totais em `images/2026/12/*.png` |
| `note_image_links` | 6 | `1` vínculo em `diary`, `5` vínculos em `note` |
| `tarefas` | 2 | Evolução de `schedules` (1 migrado via `legacy_schedule_id`) |
| `historico_tarefas` | 7 | Histórico append-only imutável |
| `lembretes_tarefas` | 3 | Lembretes ativos vinculados |
| `schedules` | 1 | Tabela legada preservada |
| `import_history` | 1.035 | Histórico completo de arquivos importados |
| `custom_dictionary` | 7 | Palavras personalizadas do corretor |
| `CONFIGURACOES` | 1 | Tema atual `'claro'` (colunas em UPPERCASE) |
| `backup_settings` | 1 | Singleton (`id=1`), `retention_days=7`, `repeat_daily=1`, `schedule_time='17:59'` |
| `login_credentials` | 1 | Singleton (`id=1`), `remember_enabled=1`, `password_protected='dpapi:AQAAANCMnd...'` |
| `password_recovery_attempts` | 0 | Controle anti-força bruta persistente |
| *FTS5 virtuais* | 3 | `diaries_fts` (1.337), `diaries_fts_trigram` (1.337), `notes_fts_trigram` (234) |

### 3.2 Diagrama Entidade-Relacionamento (ER)

```mermaid
erDiagram
    users ||--o| CONFIGURACOES : "possui preferencias (USER_ID)"
    users ||--o{ diaries : "escreve (user_id)"
    users ||--o{ note_folders : "organiza (user_id)"
    users ||--o{ notes : "cria (user_id)"
    users ||--o{ tarefas : "gerencia (user_id)"
    users ||--o{ schedules : "legado (user_id)"
    users ||--o{ import_history : "importa (user_id)"

    note_folders ||--o{ note_folders : "subpastas (parent_id)"
    note_folders ||--o{ notes : "contem (folder_id)"

    tarefas ||--o{ historico_tarefas : "registra andamento (task_id)"
    tarefas ||--o{ lembretes_tarefas : "agenda avisos (task_id)"
    schedules |o--o| tarefas : "migracao (legacy_schedule_id)"

    note_images ||--o{ note_image_links : "referenciada por (image_id)"
    diaries ||--o{ note_image_links : "owner_type=diary (trigger)"
    notes ||--o{ note_image_links : "owner_type=note (trigger)"
```

### 3.3 Dicionário Consolidado de Tabelas, Chaves, Índices e Triggers

Referência canônica: [schema.py](file:///d:/Projetos/DailyNotes/python/database/schema.py). Todas as 16 tabelas físicas, 3 virtuais FTS5, 28 índices e 11 triggers serão **100% preservados sem quebra de compatibilidade**:

| Tabela | PK / Chaves Únicas | FKs (`ON DELETE CASCADE`) | Índices & Triggers Associados |
|---|---|---|---|
| `users` | `id` (PK), `username` (`UNIQUE NOCASE`), `idx_users_cpf_lookup_unique` (parcial) | — | Campos: `username`, `full_name`, `password_hash`, `cpf_hash`, `cpf_lookup_digest`, `cpf_last2`, `role`, `can_view_all_diaries`, `is_active`, `theme_preference`, `created_at`, `updated_at` |
| `password_recovery_attempts` | `attempt_key` (PK TEXT) | — | `failed_count`, `first_failed_at`, `locked_until`, `updated_at` |
| `CONFIGURACOES` | `ID` (PK), `USER_ID` (`UNIQUE`) | `USER_ID → users(id)` | `idx_configuracoes_user_id`; 19 colunas UPPERCASE (tema, 7 cores, 3 grupos de fonte, `FOTO_PERFIL`, `MENU_RECOLHIDO`, `DATA_ALTERACAO`) |
| `diaries` | `id` (PK), `uq_user_entry_date(user_id, entry_date)` | `user_id → users(id)` | `idx_diaries_user_date`, `idx_diaries_date`, `idx_diaries_user`; **7 triggers**: 3 p/ `diaries_fts`, 3 p/ `diaries_fts_trigram`, 1 p/ `note_image_links` (`trg_diaries_img_ad`) |
| `note_folders` | `id` (PK) | `user_id → users(id)`, `parent_id → note_folders(id)` | `idx_note_folders_user`, `idx_note_folders_parent`; inclui `name_normalized`, `ignore_in_search` |
| `notes` | `id` (PK) | `user_id → users(id)`, `folder_id → note_folders(id)` | `idx_notes_user`, `idx_notes_folder`, `idx_notes_title_norm`, `idx_notes_user_updated`, `idx_notes_updated`; **4 triggers**: 3 p/ `notes_fts_trigram`, 1 p/ `note_image_links` (`trg_notes_img_ad`) |
| `note_images` | `id` (PK), `relative_path` (`UNIQUE`) | — | `idx_note_images_hash` (`file_hash` SHA-256), `original_name`, `mime_type`, `file_size`, `width`, `height`, `created_at` |
| `note_image_links` | `id` (PK), `uq_image_owner(image_id, owner_type, owner_id)` | `image_id → note_images(id)` | `idx_note_image_links_owner`, `idx_note_image_links_image`; `owner_type ∈ {'diary','note'}`, `position_index` |
| `tarefas` | `id` (PK), `idx_tarefas_legacy_schedule` (parcial) | `user_id → users(id)` | 5 índices (`user_status`, `user_due`, `user_priority`, `user_updated`, `user_title_norm`); campos normalizados (`title_normalized`, `description_normalized`, `category_normalized`), `start_date`, `due_date`, `due_time`, `priority`, `status`, `reminder_enabled`, `completed_at` |
| `historico_tarefas` | `id` (PK) | `task_id → tarefas(id)` | `idx_historico_tarefas_task(task_id, created_at, id)`; `status_at_time`, `note`, `note_normalized`, `created_at` |
| `lembretes_tarefas` | `id` (PK) | `task_id → tarefas(id)` | `idx_lembretes_tarefas_task`, `idx_lembretes_tarefas_active`; `reminder_type`, `remind_date`, `remind_time`, `advance_minutes`, `repeat_interval`, `is_active`, `is_sent`, `last_notified_date`, `notified_at` |
| `schedules` | `id` (PK) | `user_id → users(id)` | 4 índices (`user_status`, `datetime`, `user_date`, `title_norm`); tabela legada preservada |
| `import_history` | `id` (PK) | `user_id → users(id)` | `filename`, `file_path`, `entry_date`, `target_type`, `folder_id`, `folder_name`, `note_id`, `imported_at` |
| `custom_dictionary` | `id` (PK), `word` (`UNIQUE NOCASE`) | — | `word`, `created_at` |
| `backup_settings` | `id` (PK `CHECK (id = 1)`) | — | `enabled`, `target_dir`, `schedule_date`, `schedule_time`, `repeat_daily`, `retention_days`, `last_run_at`, `last_backup_file`, `updated_at` |
| `login_credentials` | `id` (PK `CHECK (id = 1)`) | — | `remember_enabled`, `username`, `password_protected`, `updated_at` |
| `diaries_fts` / `diaries_fts_trigram` / `notes_fts_trigram` | Virtual FTS5 | Sincronizadas por triggers | `diaries_fts_trigram` e `notes_fts_trigram` usam `tokenize='trigram'` sobre colunas `*_normalized` |

### 3.4 Contrato Crítico de `formatting_json` (Compatibilidade Bidirecional)

Verificado em [rich_text.py](file:///d:/Projetos/DailyNotes/python/utils/rich_text.py) e validado nos registros reais de `diario.db`:

```json
{
  "font_family": "Segoe UI",
  "font_size": 15,
  "spans": [
    { "tag": "bold", "start": "1.0", "end": "1.12" },
    { "tag": "family:Consolas", "start": "5.0", "end": "10.22" },
    { "tag": "size:20", "start": "1.0", "end": "1.12" }
  ],
  "images": [
    { "path": "images/2026/12/f3c726d3e69c603cdeda5230.png", "index": "4.0", "name": "print_20261218.png" }
  ]
}
```

> [!WARNING]
> **Armadilha Crítica de Coordenadas:** Em `diaries.content` e `notes.content` **não existe marcador textual de imagem** (a linha onde a imagem reside costuma aparecer vazia). Porém, no formato Tkinter gravado em `formatting_json`, cada imagem inline ocupa **1 posição virtual de coluna (`+1`)** na linha correspondente, e os `spans` (`"linha.coluna"`, linha 1-based / coluna 0-based, intervalo `[start, end)`) são calculados **após** a inserção das imagens. O codec C# deverá replicar exatamente essa regra na leitura e na escrita para garantir 100% de fidelidade com as 202 notas formatadas existentes.

---

## 4. Arquitetura Proposta para C# (.NET 10 LTS + WPF)

### 4.1 Princípios Arquiteturais e Fluxo de Dependências

A nova aplicação seguirá **Clean Architecture pragmática + MVVM** em 5 projetos independentes (regra de dependência sempre apontando para o centro — `Domain` não depende de nada):

```mermaid
flowchart LR
    Desktop["DailyNotes.Desktop (WPF + MVVM + Views + Temas)"] --> Application["DailyNotes.Application (Use Cases + Interfaces + Editor/SQL Core)"]
    Desktop --> Infrastructure["DailyNotes.Infrastructure (Composition Root / DI Registration)"]
    Infrastructure --> Application
    Infrastructure --> Domain["DailyNotes.Domain (Entidades + Value Objects + Regras Puras)"]
    Application --> Domain
    Tests["DailyNotes.Tests (xUnit + FluentAssertions + SQLite Real)"] --> Domain
    Tests --> Application
    Tests --> Infrastructure
```

### 4.2 Stack Tecnológica Recomendada (.NET 10 LTS)

| Categoria | Escolha Técnica | Justificativa |
|---|---|---|
| **Runtime / SDK** | `.NET 10 LTS` (`net10.0-windows10.0.19041.0` no Desktop; `net10.0` em Domain/Application/Infrastructure) | Suporte LTS, máximo desempenho de JIT/GC, suporte nativo WinRT para Toast Notifications |
| **UI Framework** | **WPF** (`UseWPF=true`) | Maduro para desktop Windows, virtualização nativa, `FlowDocument`/`RichTextBox`, `ResourceDictionary` dinâmico instantâneo |
| **MVVM** | **`CommunityToolkit.Mvvm`** | Source generators (`[ObservableProperty]`, `[RelayCommand]`), `WeakReferenceMessenger`, zero boilerplate e alta performance |
| **DI & Hosting** | **`Microsoft.Extensions.Hosting`** + **`Microsoft.Extensions.DependencyInjection`** | Ciclo de vida organizado, `IHostedService` para workers em background (lembretes, backup automático, IPC Named Pipe) |
| **Banco de Dados** | **`Microsoft.Data.Sqlite`** + **`Dapper`** | SQL explícito, controle total sobre WAL, pragmas, FTS5 trigram, `SqliteConnection.BackupDatabase()`, zero overhead de ORM pesado |
| **Logging** | **`Serilog`** + `Serilog.Sinks.File` (rolling diário, retenção) + `Serilog.Sinks.Debug` | Logs estruturados assíncronos sem dados sensíveis (mascaramento/exclusão de senhas e CPFs) |
| **Segurança** | **`Isopoh.Cryptography.Argon2`** + `System.Security.Cryptography.ProtectedData` + `HMACSHA256` | Compatibilidade bit-a-bit com hashes Argon2id, fallback PBKDF2, digest de CPF e credenciais DPAPI existentes |
| **Notificações Windows** | **`Microsoft.Toolkit.Uwp.Notifications`** | Toast nativo WinRT in-process (< 20 ms), sem spawnar `powershell.exe`, mantendo AUMID `DailyNotes.DiarioAnotacoes` e protocolo `dailynotes://` |
| **Ortografia Windows** | Interop COM direto (`ISpellCheckerFactory` / `ISpellChecker2`) em worker STA dedicado | Paridade 100% com pt-BR nativo + dicionário SQLite + sugestões no popup `Ctrl+Space` |
| **Testes Automatizados** | **`xUnit`** + **`FluentAssertions`** + **`NSubstitute`** + bancos SQLite temporários reais | Cobertura de domínio, SQL/FTS5, codec `formatting_json`, formatador SQL Oracle, backup/restore e ViewModels |

### 4.3 Decisões-Chave para Desempenho e Fluidez

1. **Inicialização rápida (< 500 ms)**:
   - Serviços leves registrados como Singleton/Scoped via DI; inicialização do banco (`DatabaseInitializer`) roda uma única vez no startup (nunca mais DDL/PRAGMA por chamada de serviço!).
   - Pool de conexões SQLite (`Pooling=True`, `Cache=Shared` avaliado vs WAL com conexões curtas otimizadas) + `PRAGMA journal_mode=WAL`, `PRAGMA synchronous=NORMAL`, `PRAGMA temp_store=MEMORY`, `PRAGMA cache_size=-32000`, `PRAGMA foreign_keys=ON` aplicados via interceptor único de conexão.
   - `ISpellChecker` e carregamento de fontes do Windows sob demanda (lazy/background), sem travar a exibição do Login.
2. **Assincronismo real (`async`/`await` + `CancellationToken`)**:
   - Todas as consultas SQLite, buscas FTS5, importações, backups, restaurações, geração de thumbnails e checagens de atualização rodam fora da UI thread.
   - Digitação na busca (Pesquisa Avançada, Árvore de Notas, Tarefas, Atalhos, Dicionário) usa debounce + cancelamento imediato de buscas anteriores via `CancellationTokenSource`.
3. **Virtualização real nas listas e grids**:
   - `VirtualizingStackPanel` (`IsVirtualizing=True`, `VirtualizationMode=Recycling`, `ScrollUnit=Pixel`) em `SearchView`, `SchedulesView`, `NotesView` (árvore), `HistoryView` e `DictionaryView`.
   - **Projeção SQL otimizada**: listagens (`NotesView`, `SearchView`, `HistoryView`, `SchedulesView`) trazem apenas os metadados necessários — **nunca carregam `content` ou `formatting_json` completos na listagem** (especialmente vital para notas de 230 KB).
   - Substituição das subqueries correlacionadas (5 por linha em `CalendarService` e 4 em `TaskService`) por **CTEs com `ROW_NUMBER()` e agregações em lote** + paginação SQL real (`LIMIT`/`OFFSET` ou keyset).
4. **Editor Rico de Alta Fluidez (`RichTextBox` / `FlowDocument` + Codec Isolado)**:
   - **`RichFormattingCodec`** (na camada `Application`, sem dependência de WPF) traduz `(content, formatting_json)` ↔ modelo intermediário `RichDocumentModel`, garantindo testes unitários exatos de ida-e-volta com as notas reais do banco.
   - Montagem do `FlowDocument` **off-tree** (construindo `Paragraph`s e `Run`s diretamente em vez de centenas de `TextRange.ApplyPropertyValue`), mantendo fluidez mesmo em notas de 230 KB.
   - **Cache LRU de thumbnails (`BitmapImage` com `DecodePixelWidth` + `Freeze()`)** carregados assincronamente sob demanda; ao fazer Undo/Redo, thumbnails já decodificados são reutilizados em memória sem tocar no disco.
   - **Autosave leve**: grava apenas `diaries`/`notes` + sincroniza vínculos de imagem **somente quando a lista de imagens da nota efetivamente mudou**, e roda coleta de lixo de imagens órfãs de forma assíncrona/agendada (nunca `os.walk` no autosave de 5s!).
   - **`Ctrl+F` em `Span<char>`**: mantém cache do texto normalizado por versão do documento para busca instantânea.
5. **Temas Dinâmicos Instantâneos (0 ms, sem recriar janelas)**:
   - Um `ThemeService` atualiza um único `ResourceDictionary` com `SolidColorBrush` congeláveis (`DynamicResource`) para os 11 temas, 7 cores customizadas, tokens WCAG do calendário e os 3 grupos de fontes (`FonteGeral`, `FonteAnotacao`, `FonteMenu`).
   - Alternar tema ou clicar em **Pré-visualizar** / **Aplicar** reflete instantaneamente em todas as telas abertas sem perder estado nem reconstruir a `MainWindow`.
6. **Workers em Background Desacoplados**:
   - `AutoBackupWorker` (`PeriodicTimer` 15s), `TaskReminderWorker` (`PeriodicTimer` 25s) e `SingleInstanceIpcService` (`NamedPipeServerStream` para `dailynotes://`, eliminando polling de arquivo a cada 800 ms) rodando em background sem bloquear a UI.

---

## 5. Estrutura de Pastas, Projetos e Versionamento GitHub

### 5.1 Estrutura da Solução em `D:\Projetos\DailyNotes\C#`

```text
D:\Projetos\DailyNotes\C#\
├── .git\                                  # Repositório Git independente (ver seção 5.2)
├── .gitignore                             # Ignora bin/, obj/, .vs/, dev-data/, *.db, *.bak, logs/
├── Directory.Build.props                  # TargetFramework, Nullable=enable, ImplicitUsings, LangVersion, Analyzers
├── Directory.Packages.props               # Central Package Management (versões NuGet centralizadas)
├── DailyNotes.sln                         # Solução principal
├── VERSION                                # Fonte única SemVer (inicia em 2.0.0-alpha.1 ou 0.1.0 — a definir)
├── CHANGELOG.md                           # Histórico próprio da versão C# (Keep a Changelog)
├── README.md                              # Documentação técnica e guia de build/execução
├── dev-data\                              # [IGNORADO NO GIT] Cópia isolada de diario.db + images/ p/ testes
└── src\
    ├── DailyNotes.Domain\                 # Camada 1: Zero dependências externas (net10.0)
    │   ├── Entities\                      # User, DiaryEntry, NoteFolder, NoteItem, TaskItem, TaskHistoryEntry,
    │   │                                  # TaskReminder, LegacySchedule, NoteImage, UserSettings, BackupSettings...
    │   ├── Enums\                         # UserRole, TaskStatus, TaskPriority, ReminderType, RepeatInterval, ConflictResolution...
    │   ├── ValueObjects\                  # Cpf, ThemePalette, FontPreferences, DateRange
    │   ├── Rules\                         # CpfValidator, TextNormalizer (paridade exata incl. Ø/ø), DateFormatterBr,
    │   │                                  # WcagContrastCalculator, SemVerComparer
    │   └── Exceptions\                    # DomainValidationException, AuthorizationException
    │
    ├── DailyNotes.Application\            # Camada 2: Casos de uso, contratos e motores puros (net10.0)
    │   ├── Abstractions\                  # IUserRepository, IDiaryRepository, INoteRepository, ITaskRepository,
    │   │                                  # ISearchRepository, ICalendarRepository, IImageStorage, IBackupService,
    │   │                                  # IPasswordHasher, ICredentialProtector, ISpellChecker, IToastNotifier...
    │   ├── Services\                      # AuthService, DiaryService, NoteService, TaskService, TaskReminderEngine,
    │   │                                  # SearchService, CalendarService, ImportService, SettingsService, UpdateService
    │   ├── RichEditor\                    # RichFormattingCodec (JSON Tk ↔ DocumentModel), MultilevelListEngine,
    │   │                                  # OracleSqlFormatter (lexer + parser + river alignment + auto-indent),
    │   │                                  # SyntaxHighlighter (XML + SQL), InNoteSearchEngine, DocumentAssistEngine
    │   ├── Import\                        # DocumentReader (TXT, DOCX, WordXML, RTF, HTML/MHTML, OLE2 .doc nativo)
    │   └── DTOs\                          # SearchResultDto, CalendarEventDto, TaskSummaryDto, BackupResultDto...
    │
    ├── DailyNotes.Infrastructure\         # Camada 3: SQLite, Dapper, Arquivos, Backups, SO Windows (net10.0-windows)
    │   ├── Persistence\
    │   │   ├── SqliteConnectionFactory.cs # WAL, PRAGMAs, pooling, caminho configurável
    │   │   ├── DatabaseInitializer.cs     # DDL compatível 100% + migrações idempotentes (1x no startup)
    │   │   ├── Repositories\              # Dapper repositories otimizados (CTEs, FTS5 trigram, projeções)
    │   │   └── DataFingerprintService.cs  # Assinatura rápida p/ invalidação seletiva
    │   ├── Security\                      # Argon2Pbkdf2PasswordHasher, CpfCryptoService, WindowsDpapiProtector
    │   ├── Storage\                       # LocalImageStorage (SHA-256, escrita atômica), IncrementalBackupEngine
    │   ├── Windows\                       # WindowsSpellCheckerCom, WindowsToastNotifier, ProtocolRegistrar,
    │   │                                  # SingleInstancePipeServer, RichClipboardService (RTF/HTML/DIB/PNG)
    │   ├── Updates\                       # GitHubReleaseUpdateClient (HttpClient nativo + SSL Windows)
    │   └── DependencyInjection.cs         # AddInfrastructure(...)
    │
    ├── DailyNotes.Desktop\                # Camada 4: Interface WPF + MVVM (net10.0-windows10.0.19041.0)
    │   ├── App.xaml / App.xaml.cs         # Host Builder, Serilog, Mutex, dailynotes://, tratamento global de erros
    │   ├── Assets\                        # icon.ico, icon.png
    │   ├── Themes\                        # ThemeManager, ResourceDictionaries (11 temas + 7 cores + 3 fontes)
    │   ├── Controls\                      # RichNoteEditor (FlowDocument + InlineImageCard + FindBar + AssistPopup),
    │   │                                  # CalendarControl, MaskedInputBehavior (DD/MM/AAAA, HH:MM, CPF, H/A/O/I/F/Q/W),
    │   │                                  # ResponsiveToolbarControl, CircularAvatarControl, KeycapBadge
    │   ├── ViewModels\                    # MainWindowViewModel, LoginViewModel, DiaryViewModel, NotesViewModel,
    │   │                                  # SchedulesViewModel, SearchViewModel, HistoryViewModel, ImportViewModel,
    │   │                                  # SettingsViewModel, UsersViewModel + ViewModels de diálogos
    │   ├── Views\                         # MainWindow + UserControls das 8 telas + Windows modais/leitores
    │   ├── Services\                      # NavigationService (cache de ViewModels), DialogService, BackgroundWorkers
    │   └── Converters\                    # ValueConverters WPF reutilizáveis
    │
    └── tests\
        └── DailyNotes.Tests\              # Camada 5: Testes automatizados (xUnit)
            ├── Domain\                    # CPF, TextNormalizer (incl. Ø/ø), WCAG, Datas BR
            ├── Security\                  # Vetores cruzados Python↔C# (Argon2id, PBKDF2, HMAC-CPF, DPAPI)
            ├── RichEditor\                # Round-trip formatting_json (incl. imagens inline), SQL Oracle, XML, Listas
            ├── Persistence\               # Schema, FTS5 trigram, ignore_in_search, migração de schedules, backup/restore
            ├── Import\                    # TXT, DOCX, RTF, HTML/MHTML, OLE2 .doc, conflitos SKIP/MERGE/REPLACE
            └── ViewModels\                # Navegação, dirty state, filtros, KPIs, atalhos
```

### 5.2 Alerta Crítico sobre Versionamento GitHub (Achado na Análise)

> [!CAUTION]
> **Atenção ao repositório Git existente em `D:\Projetos\DailyNotes`:**
> Ao inspecionar `D:\Projetos\DailyNotes`, constatamos que existe uma pasta oculta `.git` **na raiz `D:\Projetos\DailyNotes`** vinculada ao remoto `https://github.com/jeovana97/DailyNotes.git`, e atualmente o `git status` mostra todos os arquivos Python como deletados (`D ...`) e `?? python/` porque eles foram movidos para dentro de `D:\Projetos\DailyNotes\python\`.

Para atender sua exigência de **"estrutura de versionamento independente no GitHub, sem misturar o código Python antigo com o novo código C#"**, há dois cuidados fundamentais:
1. Criar um **novo repositório exclusivo no GitHub** para a versão C# (sugestão: `DailyNotes-Desktop` ou `DailyNotes-WPF`), inicializando o Git **dentro de `D:\Projetos\DailyNotes\C#`**.
2. **Evitar repositórios Git aninhados**: recomenda-se que você decida como tratar o `.git` da pasta pai `D:\Projetos\DailyNotes` (por exemplo: mover o `.git` legado para dentro de `D:\Projetos\DailyNotes\python\.git` para manter o histórico Python intacto apenas lá, **ou** adicionar `C#/` ao `.gitignore` da raiz — a primeira opção é muito mais limpa e evita qualquer risco de gitlink acidental).
3. Na nova repo C#, adotaremos desde o primeiro commit: **Conventional Commits** (`feat:`, `fix:`, `refactor:`, `perf:`, `test:`, `docs:`, `chore:`), **SemVer** (`VERSION` + `CHANGELOG.md`), branches por fase (`feat/fase-01-fundacao`, etc.) e tags anotadas por marco entregue.

---

## 6. Plano de Migração Gradual por Funcionalidades

A migração será executada em **9 fases incrementais**. Cada fase entrega software compilável, testável e validável de ponta a ponta antes de avançar para a próxima.

| Fase | Escopo e Funcionalidades Entregues | Validação / Critério de Pronto |
|---|---|---|
| **Fase 0 — Fundação, Solução, CI/Git e Isolamento de Dados** | Setup da solução `.NET 10` (5 projetos), `Directory.Build.props`, `Directory.Packages.props`, Serilog, DI/Generic Host, `SqliteConnectionFactory` (WAL + FTS5 trigram check), `DatabaseInitializer` compatível com as 16 tabelas, `.gitignore` + repo GitHub independente, cópia isolada do `diario.db` em `dev-data/` + badge `🧪 Base de Testes`. | `dotnet build` e `dotnet test` verdes; abertura somente-leitura/cópia de `dev-data/diario.db` validada; FTS5 trigram operacional; 1º commit estruturado no GitHub. |
| **Fase 1 — Domínio, Segurança, Login e Shell Principal** | Entidades, `TextNormalizer` (paridade exata incl. `Ø/ø`), `CpfValidator`, `Argon2Pbkdf2PasswordHasher`, `CpfCryptoService`, `WindowsDpapiProtector`, `AuthenticationService` completo (setup admin, login, DPAPI remember, autocadastro, recuperação 3 etapas + bloqueio progressivo + chave legada `111.111.111-11`), `UsersView`, `MainWindow` (sidebar recolhível persistente `MENU_RECOLHIDO`, avatar circular, troca rápida de usuário, alteração de senha/CPF, cache de ViewModels). | **Teste real de login na cópia do `diario.db`** usando os usuários existentes (Argon2id + CPF hash + DPAPI descriptografando a senha salva pelo Python!); testes unitários de segurança e permissões. |
| **Fase 2 — Temas Dinâmicos, Fontes e Configurações Visuais** | `ThemeManager` com `ResourceDictionary` dinâmico (11 temas + 7 cores + cálculo WCAG + 3 grupos de fontes + foto de perfil circular), `SettingsService` lendo/gravando `CONFIGURACOES`, `SettingsView` completa com **pré-visualização ao vivo** (Pré-visualizar, Aplicar, Salvar, Restaurar Padrão, Cancelar). | Troca de tema/cor/fonte instantânea (< 50 ms) sem recriar janelas; leitura fiel da linha existente em `CONFIGURACOES`; verificação de contraste WCAG. |
| **Fase 3 — Motor de Editor Rico + Diário do Dia** | `RichFormattingCodec` (compatibilidade exata `formatting_json` + imagens inline), `RichNoteEditor` WPF (`FlowDocument` off-tree, `B`/`I`/`U`/`S`, fonte/tamanho, `MAIÚSCULO`/`minúsculo`, `F5`), `MultilevelListEngine`, `InNoteFindBar` (`Ctrl+F`/`F3`/`Shift+F3`/`Esc`), Undo/Redo, autosave assíncrono (5s) + proteção de alterações não salvas, `DiaryView` completo (navegação por data, seletor de usuário, exportar TXT, imprimir). | **Teste round-trip com todas as 1.337 entradas reais do Diário** sem perda de texto, spans ou posições de imagem; digitação fluida sem travamentos. |
| **Fase 4 — Imagens Inline, Clipboard Multi-Formato, SQL Oracle, XML e Ortografia** | `LocalImageStorage` (SHA-256, `images/YYYY/MM/`, cache LRU assíncrono de thumbnails), `InlineImageCard` + `ImageViewerDialog` (zoom/exportar), `RichClipboardService` (`RTF` + `HTML Format` Base64 + `CF_DIB` + `PNG` + `UnicodeText`), `OracleSqlFormatter` (port integral com River Alignment + auto-indent `Enter`), `SyntaxHighlighter` (XML + SQL), `WindowsSpellCheckerCom` (pt-BR + `custom_dictionary`) + popup `Ctrl+Space` (ortografia + palavras + frases). | Cópia texto+imagem colando intacta no Microsoft Word e navegador; benchmark de abertura/formatação/busca na **nota real de 230 KB** < 150 ms; bateria de testes do formatador SQL Oracle espelhando os testes Python. |
| **Fase 5 — Notas & Pastas** | `NoteService` (CRUD pastas/notas, identificação estrita por ID, proteção contra ciclos, `ignore_in_search` com escolha de escopo, movimentação leve sem re-trigger desnecessário), `NotesView` com árvore virtualizada, busca debounced por título, menus de contexto + submenus cascata, modais de pasta/movimentação, reuso integral do `RichNoteEditor`. | **Teste real com as 34 pastas e 234 notas do banco** (inclusive a de 230 KB e as 198 formatadas); autosave sem recriar árvore nem travar UI. |
| **Fase 6 — Pesquisa Avançada + Leitores Somente Leitura** | `SearchService` assíncrono (FTS5 trigram + confirmação `instr()`, respeito a `ignore_in_search`, paginação real, filtros combinados, exportação CSV UTF-8 BOM `;`), `SearchView` virtualizada com navegação `◀`/`▶`, janelas `DiaryNoteReaderDialog` e `FolderNoteReaderDialog` iniciando em **`🔒 Somente Leitura`** com termos destacados, `F3`/`Shift+F3`, `Ctrl+F` e botão `✏️ Editar Nota`. | Pesquisa sobre toda a base real (`1.337` diários + `234` notas) em **< 15 ms** sem bloquear a UI; validação de paridade de resultados com o Python. |
| **Fase 7 — Agendamentos, Tarefas, Notificações Toast e Calendário Unificado** | `TaskService`, `TaskHistoryService` (append-only imutável), `TaskReminderEngine` (4 tipos + anti-repetição diária), `CalendarService` (CTEs otimizadas, sem subqueries correlacionadas), `SchedulesView` (5 KPIs, 8 abas, banner Foco do Dia, cards 100% largura virtualizados com última anotação), `TaskFormDialog`, `TaskDetailDialog`, `TaskHistoryDialog` (readonly), `HistoryView` + `CalendarControl` (temas integrados, salto por data, `+N mais`, preview rico do dia), `WindowsToastNotifier` (WinRT nativo) + protocolo `dailynotes://` + `SingleInstancePipeServer`. | Disparo e clique em Toast nativo abrindo/adiando a tarefa instantaneamente; renderização fluida do calendário sem duplo render; migração e exibição correta dos dados reais de `tarefas`/`schedules`. |
| **Fase 8 — Importação Multi-Formato, Backup Incremental, Restauração e Recursos Finais** | `DocumentReader` (`.txt`, `.docx`, Word XML, RTF, HTML/MHTML, OLE2 `.doc` nativo + fallback Word COM, `.sql`, `.xml`, `.bat`), `ImportService` assíncrono com progresso real (conflitos `SKIP`/`MERGE`/`REPLACE`, `import_history`), `ImportView`, `IncrementalBackupEngine` assíncrono em 2 fases + `.backup_manifest.json` + retenção 7 dias (com correção da poda para preservar imagens dos 7 dias!) + backup preventivo via Online Backup API (WAL-safe) + `AutoBackupWorker`, exportação em lote TXT, aba Dicionário Ortográfico, `ShortcutsDialog` (30 atalhos), `WhatsNewDialog` e `UpdateService` (GitHub Releases). | Backup e restauração completos testados em cópia isolada (0% de perda de imagens/dados); importação em lote sem congelar UI; cobertura de testes final + homologação lado a lado com o app Python. |

---

## 7. Riscos, Armadilhas Técnicas e Cuidados para Preservar os Dados

| Risco | Severidade | Mitigação Planejada |
|---|---|---|
| **1. Corrupção ou alteração acidental do banco original `python\data\diario.db`** | **Crítica** | O app C# em desenvolvimento **nunca apontará** para `python\data\diario.db`. Usará exclusivamente uma cópia descartável em `C#\dev-data\` (ignorada no `.gitignore`), com confirmação visual (`🧪 Base de Testes`) e testes automatizados rodando em bancos temporários descartáveis. |
| **2. Divergência de coordenadas `linha.coluna` em `formatting_json` com imagens inline** | **Crítica** | Criar `RichFormattingCodec` isolado com bateria de testes **round-trip** usando casos reais (incluindo texto na mesma linha após imagem, quebras extras, `family:Consolas`, `size:N`, `B/I/U/S`). Validar em massa contra os 202 registros formatados da cópia de `diario.db`. |
| **3. Incompatibilidade de autenticação (Argon2id, CPF HMAC/Hash, DPAPI)** | **Alta** | Replicar exatamente os parâmetros (`m=65536, t=2, p=1`, prefixo `"cpf::"`, chave HMAC `DailyNotes::CPF::LookupDigest::v1`, entropia DPAPI `DailyNotes::LoginCredentials::v1`, prefixo `dpapi:`) e criar testes de vetores cruzados gerados pelo Python validados pelo C#. |
| **4. Divergência de normalização textual quebrando busca FTS5 trigram** | **Alta** | Replicar exatamente a tabela latina do Python em `TextNormalizer` (incluindo **`Ø`/`ø` → `O`/`o`**, que o NFD puro do .NET não decompõe) antes da decomposição `FormD` + remoção de `NonSpacingMark` + `ToLowerInvariant().Trim()`. |
| **5. Poda de imagens no backup semanal invalidando `.db` de dias anteriores** | **Média/Alta** | Corrigir a limitação encontrada no Python: na Fase 4 da poda do backup, coletar as imagens referenciadas por **todos os arquivos `.db` retidos dentro da janela de 7 dias** na pasta de backup (não apenas o `.db` mais recente), garantindo que qualquer um dos 7 backups seja 100% restaurável. |
| **6. Cópia de segurança pré-restauração corrompida em modo WAL** | **Média/Alta** | Substituir a cópia bruta de arquivo (`File.Copy`) pela **SQLite Online Backup API** (`SqliteConnection.BackupDatabase`) com timestamp único na cópia preventiva pré-restauração, garantindo snapshot consistente mesmo com `-wal` ativo. |
| **7. Lentidão do `RichTextBox` WPF em notas gigantes (`230 KB`)** | **Média** | Montagem de `FlowDocument` off-tree em `Run`s consolidados, cache LRU assíncrono de thumbnails (`DecodePixelWidth`), `Ctrl+F` em `Span<char>` com texto normalizado em cache e highlighting assíncrono/debounced. Benchmark obrigatório usando a nota real de 230 KB na cópia de testes. |
| **8. Repositórios Git aninhados (`DailyNotes\.git` × `DailyNotes\C#\.git`)** | **Média** | Alinhar com você antes da Fase 0 a limpeza/isolamento do `.git` na pasta pai `D:\Projetos\DailyNotes` para que o repo C# no GitHub seja 100% independente. |
| **9. Tabela FTS5 duplicada (`diaries_fts`)** | **Baixa** | **Preservar** os triggers de `diaries_fts` durante toda a convivência com o aplicativo Python para manter compatibilidade retroativa 100% do arquivo `.db`; avaliar sua remoção opcional apenas após aposentadoria definitiva da versão Python. |

---

## 8. Decisões Pendentes para sua Aprovação Antes de Iniciar

Antes de criar qualquer arquivo ou iniciar a **Fase 0**, confirme por favor sua preferência sobre estes 4 pontos:

1. **Repositório GitHub independente:** Você já criou (ou prefere criar) um novo repositório no GitHub para o projeto C# (ex.: `jeovana97/DailyNotes-WPF` ou `jeovana97/DailyNotes-CSharp`)? E como prefere tratar a pasta oculta `D:\Projetos\DailyNotes\.git` (mover para `D:\Projetos\DailyNotes\python\.git` ou manter na raiz ignorando `C#/`)?
2. **Versão inicial da aplicação C#:** Deseja começar em `2.0.0-alpha.1` (marcando a geração C# como v2.x sucessora da v1.12.0 Python) ou em `0.1.0` até atingir paridade completa e lançar `1.0.0`?
3. **Nível de compatibilidade bidirecional do banco durante a transição:** Podemos assumir compatibilidade 100% do schema SQLite para que o banco existente possa ser aberto sem perda na nova versão (e, durante o desenvolvimento, trabalharemos apenas sobre uma cópia isolada em `C#\dev-data\`)?
4. **Aprovação do plano:** Podemos iniciar pela **Fase 0 (Fundação, Solução .NET 10, DI, Serilog, SQLite e Git)** e **Fase 1 (Domínio, Segurança, Login e Shell Principal)** conforme proposto?
