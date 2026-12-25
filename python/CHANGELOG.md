# Changelog

Todas as alterações notáveis deste projeto serão documentadas neste arquivo.

O formato é baseado em [Keep a Changelog](https://keepachangelog.com/pt-BR/1.0.0/),
e este projeto adere ao [Semantic Versioning (SemVer)](https://semver.org/lang/pt-BR/).

---

## [1.12.0] - 2026-12-18
### Added
- **Calendário unificado com Notas, Agendamentos e Tarefas (`services/calendar_service.py`, `views/components/calendar_widget.py`, `views/components/calendar_dialogs.py`, `views/history_view.py`):**
  - Centralizada no calendário a exibição simultânea de **Notas do Diário**, **Agendamentos** e **Tarefas** conforme suas datas, com diferenciação visual clara por tipo (cores, ícones e chips), filtros rápidos (*Todos*, *Notas*, *Agendamentos*, *Tarefas*), legenda adaptável e modal dedicado (`DayEventsDialog`) para dias com múltiplos registros sem comprometer o layout.
  - Abertura direta a partir de qualquer item do calendário: clique em **Nota** abre a anotação, clique em **Tarefa** abre a tela de detalhes com histórico e andamento (`TaskDetailDialog`) e clique em **Agendamento** abre os detalhes do agendamento (`ScheduleDetailDialog`), atualizando o calendário automaticamente ao criar, editar, concluir ou excluir registros.
- **Opção "Ignorar na Pesquisa" por pasta e subpasta (`database/schema.py`, `database/migrations.py`, `models/note.py`, `services/note_service.py`, `services/search_service.py`, `views/notes_view.py`):**
  - Adicionada coluna `ignore_in_search` em `note_folders` (identificada estritamente por ID de pasta, evitando conflitos entre pastas homônimas e preservada automaticamente em backups e restaurações).
  - Adicionada opção **"Ignorar na Pesquisa"** no menu de contexto (botão direito / `⋯`) de cada pasta com identificação visual (`🚫`) na árvore e barra de contexto, além do modal `IgnoreSearchScopeDialog` quando a pasta possui subpastas (permitindo aplicar somente à pasta selecionada ou recursivamente a todas as subpastas, respeitando configurações independentes por nível).
  - Bloqueio automático de notas pertencentes a pastas ignoradas em todas as consultas da Pesquisa Avançada, mantendo acesso, visualização e edição completamente livres em **Notas & Pastas**.
- **Persistência individual do estado recolhido/expandido do menu lateral (`database/schema.py`, `database/migrations.py`, `services/settings_service.py`, `views/main_window.py`):**
  - Adicionada coluna `MENU_RECOLHIDO` na tabela `CONFIGURACOES`, salvando automaticamente o estado da barra lateral por usuário e aplicando a preferência já na inicialização/login sem piscar no estado expandido.

### Changed
- **Otimização completa de desempenho e preservação de estado na navegação entre menus (`views/main_window.py`, `database/connection.py`, `services/backup_service.py`, `utils/theme_manager.py`, `views/history_view.py`, `views/schedules_view.py`, `views/settings_view.py`, `views/notes_view.py`, `views/diary_view.py`, `views/import_view.py`, `views/search_view.py`, `views/users_view.py`):**
  - Implementado cache unificado de telas (`_view_cache`) para todos os 8 menus, preservando integralmente o estado das telas (textos em edição não salvos, filtros e resultados de pesquisa) ao alternar entre funcionalidades e reduzindo a reabertura dos menus em ~99,6% (de ~20–30 s para ~85 ms no conjunto dos 8 menus) e a 1ª abertura em ~85%.
  - Adicionada verificação ultraleve de mutações via `get_data_fingerprint()` (< 1 ms) e cache de inicialização WAL em `database/connection.py`, sincronizando automaticamente telas em cache quando há alterações externas no banco sem reconstruir widgets nem fazer consultas redundantes.
  - Adicionado carregamento sob demanda (*lazy loading*) das 6 categorias em `SettingsView`, células e cards leves (`tk.Frame`/`tk.Button`/`tk.Label`) no Calendário, Tarefas e árvore de Pastas/Notas, além de renderização progressiva cancelável para evitar travamentos de interface.
- **Identidade visual e nomenclatura atualizadas:**
  - Aplicativo renomeado para **Anotações Inteligente** em `version.py`, `config.py`, `build_exe.py`, `installer_wizard.py`, `views/main_window.py`, `views/login_view.py`, `views/diary_view.py`, `views/components/update_dialog.py`, `services/schedule_service.py`, `services/task_reminder_service.py`, `utils/notification_utils.py` e `README.md`.
  - Item de menu lateral **"📥 Importar TXT"** renomeado para **"📥 Importar"** (`views/main_window.py`).

### Removed
- **Removido o alternador redundante "Modo Claro / Modo Escuro" do rodapé da barra lateral (`views/main_window.py`):**
  - O controle visual foi centralizado exclusivamente na tela **Configurações → Personalização**, mantendo integralmente intactas todas as persistências de tema e cores no SQLite.

### Fixed
- **Integração completa e imediata do Calendário com todos os 11 temas e cores personalizadas (`utils/theme_manager.py`, `views/components/calendar_widget.py`, `views/components/calendar_dialogs.py`, `views/history_view.py`, `views/components/dialogs.py`, `views/components/task_dialogs.py`):**
  - Eliminadas cores fixas no calendário e adicionada paleta dinâmica com cálculo de contraste (`build_calendar_palette`) e atualização instantânea de fundo, cabeçalho, dias, eventos, bordas, destaque do dia atual/selecionado, hover e janelas de detalhes ao trocar de tema sem reiniciar o aplicativo.
  - Corrigida anotação de tipo de `_chip_tokens` (`Tuple[str, str, str, str, str]`) em `utils/theme_manager.py`.
- **Alinhamento e ordenação fixa dos ícones na barra lateral (`views/main_window.py`, `views/settings_view.py`):**
  - Removido o caractere `U+FE0F` de `"⌨"` (Atalhos) e `"⚙"` (Configurações) para eliminar o espaço invisível que deslocava o ícone do teclado para a esquerda no Windows/Tkinter.
  - Garantidos alinhamento centralizado uniforme (44 px) e ordem fixa determinística dos botões da navegação e do rodapé (`Versão` → `Atalhos` → `Novidades` → `Verificar Atualização`), inclusive durante e após verificações de atualização com o menu recolhido (`_refresh_update_button_visual`) e alterações de fontes globais.
- **Erro de evento `<Button-1>` ao clicar nos cards de tarefas (`views/schedules_view.py`):**
  - Corrigida assinatura do callback de clique nos cards para aceitar argumento opcional de evento (`_e=None`), eliminando `TypeError` em cliques e disparos programáticos.

---

## [1.11.0] - 2026-12-11
### Added
- **Nova tela unificada de "Configurações" e Personalização completa do aplicativo:**
  - Menu principal **"💾 Exportar & Backup"** renomeado para **"⚙️ Configurações"** (`views/main_window.py`) com a nova tela dedicada `SettingsView` (`views/settings_view.py`) organizada em 6 categorias com separadores: **Aparência e Temas**, **Cores Personalizadas**, **Fontes e Textos**, **Foto de Perfil**, **Backup e Restauração** e **Outras Configurações**.
  - **11 temas disponíveis** (`utils/theme_manager.py`): *Claro (padrão)*, *Escuro*, *Azul*, *Roxo*, *Lilás*, *Rosa*, *Vermelho*, *Amarelo*, *Laranja*, *Verde* e *Personalizado*, com pré-visualização instantânea antes de aplicar ou salvar.
  - **Personalização individual das 7 cores da interface** (fundo da janela, painéis, menus, botões, textos, destaque/seleção e bordas/divisórias) via seletor nativo de cores ou código hexadecimal `#RRGGBB`, com cálculo automático de contraste e aviso de legibilidade.
  - **Personalização de fontes**: detecção das fontes instaladas no Windows com filtro de busca e escolha de família, tamanho e estilo (*Normal* ou *Negrito*) para **fonte geral do aplicativo**, **fonte e tamanho da área de anotações** e **tamanho dos menus e botões**, com aplicação imediata via botão **Aplicar**.
  - **Foto de perfil**: seleção de imagem **JPG, JPEG ou PNG** com validação, prévia circular, substituição e remoção (retornando ao avatar circular padrão com iniciais), exibida na área de identificação do usuário na barra lateral (expandida e recolhida) armazenando apenas o caminho do arquivo sem duplicação e com fallback seguro caso o arquivo seja removido.
  - **Persistência em SQLite (`CONFIGURACOES`)**: criada a tabela `CONFIGURACOES` (`database/schema.py`, `database/migrations.py`) e o serviço `SettingsService` (`services/settings_service.py`) com unicidade garantida por usuário (`UNIQUE(USER_ID)`), carregamento automático na inicialização/login, inclusão natural no backup/restauração e botões **Pré-visualizar**, **Aplicar**, **Salvar Configurações**, **Restaurar Padrão** (restaura apenas configurações visuais sem apagar anotações ou dados) e **Cancelar**.
- **Suporte completo a Listas Multiníveis nos editores de anotações:**
  - Criado o motor `MultilevelListController` (`utils/multilevel_list.py`) integrado ao **Diário do Dia**, **Notas & Pastas** e janelas de leitura/edição (`utils/rich_text.py`, `views/diary_view.py`, `views/notes_view.py`, `views/components/dialogs.py`), suportando listas numeradas hierárquicas automáticas (`1.`, `1.1.`, `1.1.1.`, `1.2.`, `2.`, ...) e listas com marcadores multiníveis (`•`, `◦`, `▪`, `▫`).
  - Atalhos e controles dedicados: **`Tab`** (avançar nível), **`Shift + Tab`** (retornar nível), **`Enter`** (continuar/recuar/encerrar), **`Shift + Enter`** (inserir parágrafo/observação entre itens sem quebrar a numeração), **`Backspace`** (recuar/converter em parágrafo) e 4 botões visuais na barra de ferramentas, preservando hierarquia, formatações ricas (`B`/`I`/`U`/`S`), persistência, `Ctrl+Z`/`Ctrl+Y` e cópia/colagem (`views/components/note_images.py`).
- **Formatador e Identador SQL Profissional (foco Oracle) com Auto-Identação ao pressionar Enter:**
  - Criado o motor léxico e sintático real `utils/sql_formatter.py` integrado ao botão **SQL** (`utils/syntax_highlighter.py`), aplicando alinhamento vertical (*River Alignment* estilo Oracle SQL Developer) para `SELECT`, `FROM`, `WHERE`, `AND`/`OR`, `JOIN`/`LEFT JOIN`/`INNER JOIN`, `ON`, `GROUP BY`, `HAVING`, `ORDER BY`, `UNION`, `WITH` (CTEs), `UPDATE`, `DELETE`, `INSERT`, `MERGE INTO` e subconsultas aninhadas, preservando integralmente strings, Q-quoting (`q'[...]'`), comentários (`--`, `/* */`, hints `/*+ */`), parâmetros (`:P`, `&V`), operador `(+)` e funções Oracle (`DECODE`, `NVL`, `NVL2`, `TO_DATE`, `TRUNC`, `LISTAGG`).
  - Formata apenas o trecho selecionado ou detecta seletivamente os blocos SQL em notas mistas (sem alterar textos em português, formatações ricas, listas ou imagens inline), aplicando fonte monoespaçada `Consolas` persistente no `formatting_json` e suporte completo a `Ctrl+Z`/`Ctrl+Y`.
  - **Auto-identação SQL automática ao pressionar `Enter` (`compute_sql_enter_indent`)**: mantém o alinhamento de campos após vírgula no `SELECT`, cláusulas principais, subconsultas e funções multi-linha durante a digitação, preservando a fonte `Consolas` e permitindo saída limpa com `;` ou segundo `Enter`.
- **Atalhos de preenchimento rápido em todos os campos de data (`DD/MM/AAAA`):**
  - Centralizadas em `utils/input_masks.py` as teclas rápidas **`A`** (amanhã), **`O`** (ontem), **`H`** (hoje), **`I`** (primeiro dia do mês atual), **`F`** (último dia do mês atual), **`Q`** (01/01 do ano atual) e **`W`** (31/12 do ano atual), considerando automaticamente dias de cada mês e anos bissextos em todos os módulos do aplicativo.
- **Botão "⌨️ Atalhos" e janela pesquisável "Atalhos do Sistema":**
  - Adicionado catálogo centralizado auditado (`utils/shortcuts_registry.py`), janela modal informativa com pesquisa instantânea por funcionalidade ou teclas (`views/components/shortcuts_dialog.py`) e botão **`⌨️ Atalhos`** posicionado acima de **`✨ Novidades`** na barra lateral (`views/main_window.py`).
- **Identificação visual de ambiente de desenvolvimento ("🧪 Base de Testes"):**
  - Exibida automaticamente abaixo de "Diário de Anotações" (barra lateral, tela de login e título da janela) exclusivamente quando executado via `python main.py` (`config.is_dev_mode()`), ausente no executável compilado de produção.

### Changed
- **Obrigatoriedade de CPF restrita ao perfil Administrador:**
  - Ajustada a regra de validação em `services/authentication_service.py`, `views/login_view.py`, `views/users_view.py` e `views/main_window.py` para exigir CPF obrigatório apenas para usuários com perfil **Administrador**, tornando o campo opcional para usuários comuns (sem bloquear cadastro, login ou uso) e solicitando CPF na recuperação de senha somente quando cadastrado.
- **Reorganização de Backup e Dicionário dentro de Configurações:**
  - Adaptada `views/backup_view.py` em modo modular para reutilizar sem duplicação os painéis de Backup Manual/Automático, Restauração, Exportação em Lote TXT e Dicionário Ortográfico dentro de `SettingsView`.

### Fixed
- **Exibição e alinhamento do botão "Abrir Nota" na Pesquisa Avançada:**
  - Corrigido o layout dos cards de resultado em `views/search_view.py` para que nomes extensos de arquivos/notas nunca sobreponham, desalinhem ou ocultem o botão **Abrir Nota**, mantendo-o sempre visível e responsivo em diferentes tamanhos de janela.
- **Conflito entre `Backspace` e auto-identação SQL do `Enter`:**
  - Isolados os handlers `_on_backspace_key` e `_on_return_key` em `utils/multilevel_list.py` com verificação explícita de `keysym`, garantindo que `Backspace` em comandos SQL apague apenas o caractere ou espaço anterior sem aplicar quebras de linha ou reidentação.
- **Fallback de colagem `CF_HTML` com imagens embutidas no Windows:**
  - Aprimorado `EditorImageManager.try_paste_from_clipboard` (`views/components/note_images.py`) para consultar o formato `HTML Format` mesmo quando `tk.clipboard_get()` retornar vazio.

---

## [1.10.0] - 2026-12-07
### Added
- **Suporte completo à inclusão de imagens diretamente no conteúdo das notas:**
  - Adicionado botão **`🖼️`** e opção **`🖼️ Inserir Imagem...`** no menu de contexto do **Diário do Dia** (`views/diary_view.py`), **Notas & Pastas** (`views/notes_view.py`) e janelas de leitura/edição (`DiaryNoteReaderDialog` e `FolderNoteReaderDialog` em `views/components/dialogs.py`), além da colagem direta de prints da área de transferência e exibição na pré-visualização do **Histórico & Calendário** (`views/history_view.py`).
  - Criados os componentes `InlineImageCard`, `ImageViewerDialog` (visualização ampliada com zoom, cópia e exportação de cópia) e `EditorImageManager` (`views/components/note_images.py`), integrados à formatação rica (`utils/rich_text.py`) e ao histórico de **Desfazer (`Ctrl+Z`) / Refazer (`Ctrl+Y`)** (`utils/editor_history.py`), preservando a posição exata de cada imagem no texto.
  - Criado o serviço `ImageService` (`services/image_service.py`) armazenando os arquivos físicos na pasta dedicada `images/` na raiz do aplicativo (`config.py`), separada do SQLite, com caminhos relativos POSIX portáteis, deduplicação por hash **SHA-256**, tabelas relacionais `note_images` e `note_image_links` com triggers automáticos (`database/schema.py`, `database/migrations.py`), preservação em movimentações de notas/pastas (`services/diary_service.py`, `services/note_service.py`) e limpeza segura de arquivos órfãos sem vínculo.
- **Backup incremental de imagens com sincronização segura e restauração completa:**
  - Atualizado `BackupService` (`services/backup_service.py`) e `views/backup_view.py` para incluir a pasta `images/` em backups manuais e automáticos utilizando estratégia incremental em duas fases (*Two-Phase Commit* com manifesto `.backup_manifest.json`): copia somente imagens novas ou modificadas, evita recópia de arquivos inalterados e remove do backup imagens excluídas apenas após a confirmação integral do backup (protegendo contra interrupções ou falhas).
  - Restauração do backup atualizada para recuperar o banco SQLite, todas as imagens e seus vínculos com as notas, validando a integridade e bloqueando restaurações incompletas caso faltem imagens vinculadas.
- **Cópia e transferência de imagens junto com o texto (interno e para aplicativos externos):**
  - Criado o utilitário multi-formato `utils/rich_clipboard.py` gravando simultaneamente na área de transferência do Windows os formatos **`Rich Text Format` (`CF_RTF` com `\pict\pngblip`/`\pict\jpegblip`)** para **Microsoft Word/Office/LibreOffice**, **`HTML Format` (`CF_HTML` com imagens embutidas em Data URI Base64 e offsets UTF-8 em bytes)** para **navegadores e editores web**, **`CF_UNICODETEXT`** para texto simples e **`CF_DIB` + `PNG` + `RTF` + `HTML`** ao copiar uma imagem isolada — sem depender de caminhos locais.
  - Suporte completo a **`Ctrl+C`**, **`Ctrl+X`** e **`Ctrl+V`** (além do botão **`📋 Copiar`** nos cards de imagem, no visualizador e nas janelas de leitura) preservando texto, formatação rica (`B`, `I`, `U`, `S`, fonte, tamanho, alinhamento) e imagens nas posições exatas, inclusive com colagem de `HTML Format` externo contendo imagens embutidas.
- **Recuperação de senha utilizando CPF como palavra-chave:**
  - Adicionada validação oficial de CPF (11 dígitos, rejeição de sequências repetidas e verificação dos dois dígitos verificadores pelo módulo 11 em `utils/validators.py`) e máscara automática **`000.000.000-00`** (`attach_cpf_mask` em `utils/input_masks.py`).
  - Campo **CPF obrigatório** adicionado em todos os novos cadastros: **Configuração Inicial do Administrador**, **Novo Cadastro de Usuário** (`views/login_view.py`) e **Cadastro de Usuários pelo Administrador** (`views/users_view.py`).
  - Para contas já cadastradas sem CPF (sem atribuição automática de CPF na migração), adicionado o modal **`RegisterCpfDialog`** e indicador/botão **`🪪 Cadastrar CPF`** no perfil (`views/main_window.py`), solicitando o preenchimento e validação do CPF no próximo acesso antes de habilitar a recuperação de senha, além de suporte de vinculação na gestão de usuários (`views/users_view.py`).
  - Adicionada a opção **`Esqueci minha senha`** na tela de login (`views/login_view.py`) com validação de Usuário + CPF e definição de nova senha sem exibir a senha antiga. Para contas ativas legadas sem CPF que esqueceram a senha, informar **`111.111.111-11`** exige obrigatoriamente o cadastro e confirmação de um CPF verdadeiro antes de liberar a redefinição da senha (gravando CPF e nova senha atomicamente e desativando `111.111.111-11` em seguida).

### Security
- **Proteções de segurança na recuperação de senha por CPF (`services/authentication_service.py`, `database/schema.py`, `database/migrations.py`, `models/user.py`):**
  - CPF armazenado exclusivamente por hash seguro (**Argon2id/PBKDF2** com salt aleatório em `cpf_hash`) e digest **HMAC-SHA256** único (`cpf_lookup_digest`), mantendo apenas os 2 últimos dígitos (`cpf_last2`) para exibição mascarada (`•••.•••.•••-XX`), nunca em texto puro no banco.
  - Proteção anti-enumeração com mensagens genéricas idênticas e equalização de tempo de resposta para evitar identificar se um CPF ou usuário possui cadastro no sistema.
  - Controle persistente contra força bruta na tabela `password_recovery_attempts` com bloqueio progressivo (5 a 30 minutos após excesso de tentativas falhas por usuário ou globais), mantido mesmo após reiniciar o aplicativo.
  - Redefinição de senha via token efêmero de uso único (expiração de 5 minutos), gravando apenas o novo hash de senha (preservando integralmente os demais dados e configurações do usuário) e limpando credenciais salvas antigas.

---

## [1.9.0] - 2026-12-03
### Added
- **Pesquisa rápida dentro da nota (`Ctrl + F`):**
  - Adicionado novo componente compacto de pesquisa interna (`views/components/in_note_find_bar.py` — `InNoteFindBar`) integrado ao **Diário do Dia**, **Notas & Pastas** e às janelas de leitura/edição (`DiaryNoteReaderDialog` e `FolderNoteReaderDialog`), com despacho global inteligente no `MainWindow` sem interferir na Pesquisa Avançada.
  - Destaca visualmente em tempo real todas as ocorrências encontradas no texto (insensível a maiúsculas e acentuação), exibe o contador de resultados (`X/N`), permite navegar entre ocorrências anterior e próxima (`Enter`, `Shift+Enter`, `F3`, `Shift+F3` e botões) e fecha com `Esc` retornando o foco normalmente à edição da nota.
- **Flag "Salvar usuário e senha" na tela de login:**
  - Adicionada opção na tela de login (`views/login_view.py`) para memorizar as credenciais de acesso no dispositivo local utilizando criptografia nativa do Windows (**DPAPI** — `CryptProtectData`/`CryptUnprotectData`) persistida na tabela `saved_login_credentials` (`database/schema.py`, `database/migrations.py`, `services/authentication_service.py`).
  - Os campos de usuário e senha são preenchidos automaticamente na abertura do aplicativo apenas quando a opção está marcada; ao desmarcá-la, os dados salvos são removidos imediatamente.
- **Botão dedicado `📜 Histórico` para visualização cronológica somente leitura das tarefas:**
  - Adicionado botão específico **`📜 Histórico`** em cada card da tela de **Agendamentos & Tarefas** (`views/schedules_view.py`) para abrir a nova janela dedicada `TaskHistoryDialog` (`views/components/task_dialogs.py`).
  - Exibe o resumo da tarefa e todas as alterações e anotações anteriores em **ordem cronológica** (`#1`, `#2`, `#3`...) estritamente em modo **🔒 Somente visualização** (sem nenhuma opção de editar, incluir, alterar ou excluir registros), com suporte à seleção de texto e cópia individual (`📋 Copiar`) ou completa (`📋 Copiar Tudo`).

### Changed
- **Melhorias na tela de Agendamentos & Tarefas:**
  - **Grid de todas as tarefas (`views/schedules_view.py`):** removido o painel lateral fixo para exibir o grid em **100% da largura** da tela, com ajuste dinâmico do tamanho e quebra de linha conforme o conteúdo da tarefa e exibição integral da **última anotação registrada** (`💬 Última anotação`) em cada card.
  - **Nova tela de detalhes da tarefa (`TaskDetailDialog` em `views/components/task_dialogs.py`):** ao clicar em uma tarefa (ou em **`🔍 Detalhes`**), abre-se uma janela dedicada contendo as **Informações Gerais** estritamente em modo **🔒 Somente visualização** (sem permitir alterações nessa área), as **Opções de Edição e Ações** e o **Histórico e Andamento**.
  - **Histórico da tarefa adaptativo e copiável (`SelectableAutoHeightText`):** ajustado o grid do histórico para recalcular dinamicamente a altura conforme o tamanho real do texto, permitindo selecionar trechos com mouse/`Ctrl+A`/`Ctrl+C`/menu direito e copiar rapidamente cada anotação (`📋 Copiar`).
- **Padronização de máscaras automáticas e validação estrita de Data (`DD/MM/AAAA`) e Horário (`HH:MM`) em todo o sistema:**
  - Criado o módulo centralizado `utils/input_masks.py` (`attach_date_mask`, `attach_time_mask`, `validate_br_date_strict`, `validate_hm_time_strict`) e adicionado `validate_time` em `utils/validators.py`, aplicando automaticamente barras (`/`) e dois-pontos (`:`) durante a digitação (incluindo suporte a `NumLock` no Windows, `BackSpace`/`Delete` fluidos, colagem com normalização automática e preenchimento rápido sem zero à esquerda).
  - Aplicada a padronização com feedback visual e bloqueio de datas/horários inválidos ou incompletos em todos os 15 campos de data e horário do aplicativo: **Cadastro e Edição de Tarefas e Lembretes** (`views/components/task_dialogs.py`), **Filtros de Agendamentos & Tarefas** (`views/schedules_view.py`), **Filtros da Pesquisa Avançada** (`views/search_view.py`), **Agendamento de Backup Automático** (`views/backup_view.py`) e **Navegação do Calendário** (`views/components/calendar_widget.py`).

### Fixed
- **Pesquisa Avançada abrindo notas de Pastas & Arquivos em modo somente leitura:**
  - Criada a janela dedicada `FolderNoteReaderDialog` (`views/components/dialogs.py`) e atualizado o fluxo de abertura na Pesquisa Avançada (`views/search_view.py` e `views/main_window.py`) para que resultados de **Pastas e Arquivos** sejam abertos inicialmente em modo **🔒 Somente Leitura** (seguindo o mesmo comportamento das notas do Diário), mantendo destaque dos termos pesquisados, navegação `F3`/`Shift+F3`, atalho `Ctrl+F` e botões para habilitar edição ou abrir diretamente em Notas & Pastas.
- **Corrigido o comportamento do atalho `Ctrl + Space` no editor:**
  - Substituída a troca automática direta em `utils/editor_shortcuts.py` por um menu flutuante interativo (`_SuggestionsPopup`) exibindo a lista de possíveis palavras para substituição, permitindo navegar pelas sugestões e confirmar com **`Enter`** ou clique (ou cancelar com **`Esc`**), evitando substituições incorretas.

---

## [1.8.2] - 2026-12-01
### Fixed
- **Mantida a formatação de texto (`B`, `I`, `U`, `S`) durante digitação rápida:**
  - Substituído o controle anterior de eventos `<KeyPress>`/`<KeyRelease>` em `utils/rich_text.py` por um hook leve em Tcl puro (`_install_insert_hook` / `_on_user_insert`) que intercepta inserções interativas de forma atômica no `tk.Text`, garantindo que **Negrito (`B`)**, **Itálico (`I`)**, **Sublinhado (`U`)** e **Riscado (`S`)** permaneçam ativos e aplicados mesmo em digitação rápida (*key rollover*, `Shift`, acentos/dead-keys, auto-repeat e substituição de seleção).
  - Preservados os estados `B/I/U/S` ativos para digitação contínua ao trocar a família ou o tamanho da fonte sem seleção.
- **Corrigida a movimentação e organização de pastas e subpastas com nomes iguais (identificação estrita por ID):**
  - Atualizado `NoteService.get_folder_tree_options` (`services/note_service.py`) para gerar rótulos **100% únicos** com o caminho hierárquico completo nas subpastas (ex.: `Clientes / Fiscal`, `Clientes / Fiscal / Fiscal`) e indicação explícita `(Raiz)` para pastas homônimas na raiz, eliminando colisões de rótulo nos seletores.
  - Adicionada operação transacional atômica `NoteService.update_folder` (e consolidado `move_folder`) validando ciclos e duplicidade de irmãs no destino final exclusivamente por ID, sem jamais alterar `notes.folder_id` nem desmontar subpastas filhas durante a movimentação.
  - Corrigidos todos os seletores de pasta em `views/notes_view.py` (`FolderDialog`, `MoveNoteDialog`, `SelectImportFolderDialog` e `NotesView`) e `views/import_view.py` para mapear e rastrear pastas exclusivamente pelos seus **IDs**, preservando o `folder_id` real da nota ativa no editor ao renomear ou mover pastas (evitando transferências indevidas de notas entre pastas de mesmo nome), exibindo o caminho atual completo em `FolderDialog`, expandindo todos os ancestrais do destino e adicionando o submenu rápido **📂 Mover pasta para** por ID.

---

## [1.8.1] - 2026-11-27
### Fixed
- **Corrigida lentidão e travamento na abertura do Diário do Dia, troca de dias (Anterior / Hoje / Próximo) e colagem de textos (`Ctrl+V`):**
  - Substituído o loop caractere-a-caractere (`O(N)`) em `utils/rich_text.py` (`_recompute_composite_fonts` e `_range_fully_has_tag`) por algoritmo sweep-line de intervalos (`O(K log K)`) com inserção em lote e cache da fonte base aplicada, reduzindo a troca de dias com formatação rica em até **15x**.
  - Otimizado o destaque de sintaxe XML/SQL em `utils/syntax_highlighter.py` com `OffsetMapper` (`O(log L)` em Python puro), aplicação de tags em lote, cache de configuração por tema, passagem única para notas com XML+SQL combinados, busca binária em trechos protegidos e destaque incremental (`auto_highlight_range`) apenas nas linhas afetadas durante a colagem (`Ctrl+V`), reduzindo as chamadas Tcl/Tk em até **90x**.
  - Movida a verificação ortográfica automática do Windows (`services/spellcheck_service.py`) para worker assíncrono em thread STA dedicada (`check_text_async`) com descarte automático de checagens obsoletas e aplicação de marcações em lote, eliminando congelamentos da interface durante abertura, troca de dia e colagem.
  - Removidos reflows síncronos (`update_idletasks`) durante a colagem e salvamento automático silencioso no **Diário do Dia** (`views/diary_view.py`) e em **Notas & Pastas** (`views/notes_view.py`), além de ignorar teclas puras de navegação em `_on_text_modified` e otimizar snapshots de `EditorHistoryManager` (`utils/editor_history.py`).
  - Adicionado cache inteligente da instância de `DiaryView` no `MainWindow` (`views/main_window.py`) para evitar reconstruir todos os botões e barras ao alternar entre o Diário e outros menus, mantendo recarga automática da data e posicionamento do cursor ao final do texto.

---

## [1.8.0] - 2026-11-26
### Added
- **Gerenciador Completo de Tarefas no menu Agendamentos** (estilo Microsoft To Do integrado ao Diário):
  - Novas tabelas SQLite dedicadas (`tarefas`, `historico_tarefas`, `lembretes_tarefas`) com integridade referencial (`ON DELETE CASCADE`) e migração automática segura e idempotente dos agendamentos legados (`schedules`), mantendo compatibilidade total com backup e restauração.
  - Cadastro e edição completos (`views/components/task_dialogs.py` — `TaskFormDialog`) com título, descrição inicial, data de início, data prevista, horário opcional, prioridade (**Baixa**, **Média**, **Alta**, **Urgente**), status (**Pendente**, **Em andamento**, **Concluída**, **Cancelada**), categoria opcional e configuração detalhada de lembretes.
  - Histórico cronológico imutável de andamento (`services/task_history_service.py`) preservando todas as observações e mudanças de status com data, horário e status no momento, sem sobrescrever registros anteriores.
  - Conclusão automática com registro de data/hora (`completed_at`) e reabertura preservando integralmente todo o histórico.
  - Tela principal em layout Split-View (`views/schedules_view.py`) com indicadores clicáveis (*Pendentes*, *Em andamento*, *Concluídas*, *Atrasadas*, *Para hoje*), 8 abas de filtro, destaque de tarefas do dia, pesquisa por título/descrição/conteúdo do histórico, filtros por período/status/prioridade, ordenação por 4 critérios, alteração rápida de status na listagem e painel completo de detalhes (*Informações gerais*, *Ações* e *Andamento*).
  - Sistema modular de lembretes vinculados às tarefas (`services/task_reminder_service.py`) com suporte a data/horário personalizados (com repetição), aviso no dia do vencimento, aviso antecipado, lembrete diário de tarefa atrasada, prevenção contra notificações repetidas e protocolo Toast (`dailynotes://task/open` e `dailynotes://task/snooze`).
- **Importação de documentos Word (`.doc` e `.docx`)**: novo leitor universal (`utils/document_reader.py`) integrado à tela de Importação, Notas & Pastas e Diário, com suporte a OOXML (`.docx`), OLE2 binário (`.doc` via Word COM + extrator nativo em Python puro), RTF, Word 2003 XML plano, HTML/MHTML e texto puro, preservando parágrafos, tabelas e codificações e ignorando arquivos temporários (`~$`).
- **Atalhos produtivos de edição (`utils/editor_shortcuts.py`)** no Diário do Dia, Notas & Pastas e janela de leitura/edição:
  - **`F5`**: insere a data e hora atual (`DD/MM/AAAA HH:MM`) na posição do cursor com suporte completo a `Ctrl+Z`.
  - **`Ctrl + Space`**: completa a frase/sugestão do corretor ou corrige automaticamente erro ortográfico sob o cursor ou ao final do texto, integrado ao histórico de desfazer.

### Changed
- **Performance da Pesquisa Avançada**: adicionados índices virtuais **SQLite FTS5 `trigram`** (`diaries_fts_trigram` e `notes_fts_trigram`) com backfill automático, consultas otimizadas em C nativo para substrings sem acento, cards leves e paginação progressiva na interface (`views/search_view.py`), reduzindo drasticamente o tempo de pesquisa em grandes bases.

### Fixed
- Corrigida a importação de arquivos com extensão `.docx` que internamente possuem formato RTF, OLE2 binário, Word XML plano, HTML/MHTML ou texto simples (eliminando o erro `File is not a zip file`), passando a identificar o formato real pela assinatura de bytes do arquivo.

---

## [1.7.0] - 2026-11-24
### Added
- Suporte e botão **Itálico (`I` / `Ctrl+I`)** no **Diário do Dia**, em **Notas & Pastas** e na janela de leitura/edição (`DiaryNoteReaderDialog`), combinável com Fonte, Tamanho, Negrito, Sublinhado e Riscado com persistência em `formatting_json`.
- Gerenciador unificado de histórico (`utils/editor_history.py` — `EditorHistoryManager`) com snapshots completos de texto, formatação rica, coloração XML/SQL, cursor e seleção.

### Fixed
- Corrigido o **Desfazer (`Ctrl+Z` / `↩️`)** e **Refazer (`Ctrl+Y` / `Ctrl+Shift+Z` / `↪️`)** para desfazer e refazer passo a passo todas as ações dos botões da barra (troca de fonte, tamanho da fonte, negrito, itálico, sublinhado, riscado, MAIÚSCULO/minúsculo, formatação/coloração XML e SQL, limpar cores e nova anotação) além de qualquer edição de texto (digitação, colagem, recorte e substituição ortográfica) no Diário, Notas & Pastas e janela de leitura/edição.
- Corrigido o aumento indevido no tamanho da fonte ao aplicar **Negrito (`B`)** (e Itálico), alinhando o cálculo da fonte em pixels negativos escalados pelo DPI (`-round(size * scaling)`) com o padrão interno do `CTkFont`.
- Garantido o retorno imediato do foco ao editor após seleção em dropdowns (`CTkComboBox`) de fonte/tamanho e ações da barra para que `Ctrl+Z` responda de imediato.

---

## [1.6.0] - 2026-11-22
### Added
- Formatação rica de texto no **Diário do Dia**, em **Notas & Pastas** e na janela de leitura/edição (`DiaryNoteReaderDialog`): seletores de **Fonte** e **Tamanho**, além de botões combináveis de **Negrito (`B` / `Ctrl+B`)**, **Sublinhado (`U` / `Ctrl+U`)** e **Riscado (`S`)**, aplicáveis tanto sobre texto selecionado quanto globalmente/durante a digitação contínua.
- Motor dedicado de formatação (`utils/rich_text.py`) com persistência em JSON (`formatting_json`) nas tabelas `diaries` e `notes` (com migração incremental automática para bancos antigos), preservando integralmente o texto puro para busca FTS5, busca sem acentos, destaque `F3`, corretor ortográfico e exportações.
- Renderização da formatação rica salva também na pré-visualização diária da tela **Histórico & Calendário**.
- Botão **✨ Novidades** no rodapé da barra lateral com modal dedicado (`WhatsNewDialog`) para consultar offline o histórico completo de novidades de cada versão diretamente a partir do `CHANGELOG.md`, sem precisar abrir a tela de verificação de atualização.

### Changed
- `ResponsiveToolbar` ampliada para aceitar widgets arbitrários (`add_widget`) e estilos de fonte sublinhado/riscado nos botões da barra de formatação.
- Detecção de alterações não salvas e salvamento automático nos editores atualizados para considerar mudanças exclusivas de formatação (fonte, tamanho, negrito, sublinhado ou riscado).
- Empacotamento PyInstaller (`diario_anotacoes.spec` e `diario_anotacoes_onedir.spec`) atualizado para incluir `CHANGELOG.md` no executável final.

---

## [1.5.0] - 2026-11-19
### Added
- Pesquisa Avançada ampliada com seletor de escopo (**Diário e Pastas**, **Somente Diário** e **Pastas e Arquivos**), exibindo selo visual identificando a origem (**📔 Diário** ou **📁 Pasta & Arquivos** com caminho completo da pasta e título da nota) e botão para abrir diretamente na pasta correspondente.
- Destaque automático insensível a maiúsculas e acentuação de todas as palavras-chave pesquisadas e navegação por teclado com **`F3`** (próxima ocorrência) e **`Shift+F3`** (ocorrência anterior) tanto na janela de visualização do Diário quanto nas notas abertas de Pastas & Arquivos, com indicador de progresso `🔍 X/N (F3 ▸)`.
- Botão rápido **🔄 Trocar Usuário** na barra lateral com modal dedicado (`SwitchUserDialog`) para alternar entre contas ativas sem voltar à tela de login.
- Botão **◀ / ▶** no menu lateral para recolher a barra apenas em ícones (com tooltips) e ampliar a área útil da tela aberta à direita, além de barra de rolagem fina (`6 px`), suave e auto-oculta quando a altura da janela for reduzida.
- Estrutura profissional de versionamento com arquivo `VERSION` como fonte única de verdade (integrada ao `version.py` e empacotamento PyInstaller), `CHANGELOG.md` padronizado e regra permanente de processo em `.agent/rules/versioning.md`.

### Changed
- Exportação CSV da Pesquisa Avançada atualizada para incluir as colunas **Origem** (`Diário` ou `Pasta e Arquivos`) e **Título / Pasta**.
- Ícone do menu **Notas & Pastas** ajustado para `📁` para renderização nítida e centralizada no modo recolhido.

### Fixed
- Corrigido o corte/achatamento do botão **OK** e demais botões inferiores em diálogos modais (`MessageDialog` e `UnsavedChangesDialog`) com ajuste automático de altura ao conteúdo real (`_fit_modal_height`).

---

## [1.4.1] - 2026-11-16
### Fixed
- Corrigido o erro `[WinError 740]` ao abrir o instalador durante a atualização automática a partir de versões anteriores (`v1.3.1`), passando a solicitar elevação UAC sob demanda apenas quando a pasta de destino exigir privilégios administrativos (ex.: `C:\Program Files\DiarioAnotacoes`).
- Corrigido o cálculo de quebra de linha (`wraplength`) no card de segurança da janela de atualização considerando a escala DPI do monitor (`125%`/`150%`).

---

## [1.4.0] - 2026-11-16
### Added
- Identidade própria (`DailyNotes - Diário de Anotações`) e ícone do aplicativo nas notificações nativas do Windows via registro de `AppUserModelId`.
- Botões nativos de ação direta (**Abrir Agendamento** e **Adiar 10 min**) nas notificações Toast do Windows com suporte a protocolo customizado `dailynotes://`.
- Pré-visualização completa da anotação de um dia específico na tela **Histórico & Calendário** ao clicar em uma data do calendário, com botão para retornar à listagem completa do mês.
- Tooltips flutuantes exibindo o nome completo das ações ao passar o mouse sobre todos os ícones das barras de ferramentas no **Diário do Dia** e em **Notas & Pastas**.

### Changed
- Pasta padrão do assistente de instalação alterada para `C:\Program Files\DiarioAnotacoes`, com preservação automática do local real de instalação durante atualizações (`--install-dir`).
- Fallback automático do diretório de dados (`DATA_DIR`) para `%LOCALAPPDATA%\DiarioAnotacoes\data` quando instalado em diretórios protegidos pelo Windows.
- Ao retornar ao **Diário do Dia** a partir de outros menus, o cursor e a rolagem vão automaticamente para o final do texto quando já houver conteúdo registrado.

### Fixed
- Corrigido o posicionamento do cursor após colagem (`Ctrl+V` / `Windows+V`) para permanecer exatamente no final do texto colado, em vez de ir para o final do arquivo.

---

## [1.3.1] - 2026-11-13
### Fixed
- Corrigido o erro `[SSL: CERTIFICATE_VERIFY_FAILED]` na verificação e download de atualizações via GitHub Releases no executável empacotado, carregando certificados dos repositórios `ROOT` e `CA` do Windows com fallback SSL automático.

---

## [1.3.0] - 2026-11-12
### Added
- Novo menu **Agendamentos** com cadastro de lembretes por data, horário, prioridade e repetição, além de verificador periódico e notificações nativas do Windows.
- Suporte à importação e exportação de arquivos nos formatos `.xml`, `.bat` e `.sql` no menu **Notas & Pastas** e na tela de **Importação**.
- Centralização inteligente das janelas e diálogos modais considerando múltiplos monitores e a área útil da tela principal.

### Changed
- Pastas no menu **Notas & Pastas** passam a iniciar minimizadas/recolhidas por padrão, exibindo suas notas apenas quando clicadas.

---

## [1.2.0] - 2026-11-08
### Added
- Barras de ferramentas responsivas (`ResponsiveToolbar`) com menu de transbordamento `»` quando a janela estiver estreita.
- Painel de configuração do Backup Automático agendado com retenção rotativa semanal (7 dias).

### Changed
- Botões de ação e formatação convertidos para símbolos compactos no **Diário do Dia** e em **Notas & Pastas**.

### Fixed
- Corrigida a visibilidade dos botões **Salvar Novo Usuário** e **Cancelar** no modal do Gerenciador de Usuários em diferentes resoluções e escalas DPI.

---

## [1.1.0] - 2026-11-07
### Added
- Controle de versão centralizado e verificação automática de novas releases no GitHub com download do instalador e preservação integral do banco de dados local (`diario.db`).
- Suporte a desfazer/refazer (`Ctrl+Z` / `Ctrl+Y`), formatação e destaque colorido para XML e SQL, e módulo de **Notas & Pastas**.

---

## [1.0.0] - 2026-11-06
### Added
- Versão inicial completa do **Diário de Anotações Inteligente (DailyNotes)** com SQLite, autenticação Argon2, pesquisa avançada FTS5, calendário interativo, importação/exportação de arquivos `.txt`, corretor ortográfico nativo do Windows e instalador Windows.
