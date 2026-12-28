# Changelog — Anotações Inteligente

Todas as alterações relevantes do projeto oficial **Anotações Inteligente** (C# / .NET 10 / WPF) são registradas neste arquivo seguindo [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e [Semantic Versioning](https://semver.org/).

> O histórico da geração anterior em Python (séries `1.1.0` a `1.12.0`) permanece preservado em [`python/CHANGELOG.md`](python/CHANGELOG.md).

---

## [2.0.1] - 2026-12-28 (Estabilização e Correções Gerais)

### Fixed
- **Notas & Pastas (Salvar, Auto-Save do Título e Pasta Destino):** corrigido o botão **💾 Salvar** desabilitado na criação/edição de notas, habilitado o auto-salvamento (5s) e `Ctrl+S` na edição do título, e corrigida a vinculação da pasta selecionada para que novas notas sejam gravadas na pasta escolhida (e não na Raiz).
- **Persistência de `TAB` nas Notas:** corrigida a gravação do espaçamento/recuo aplicado com `TAB` e `Shift+TAB` em parágrafos comuns ao salvar e reabrir notas, mantendo 100% intacto o comportamento das listas multiníveis.
- **Leitor da Pesquisa Avançada:** corrigida a abertura das notas para posicionar sempre no início do conteúdo (mantendo destaques e `F3` / `Shift+F3`) e restaurado o botão **📋 Copiar** com suporte a texto formatado e imagens.
- **Importação de Notas:** corrigida a duplicação da pasta Raiz no seletor e adicionada atualização imediata da árvore de **Notas & Pastas** após importar documentos, exibindo as notas instantaneamente na pasta de destino.
- **Cores Personalizadas do Texto:** corrigida a aplicação imediata da cor configurada pelo usuário (`CorTexto`) no editor de notas e no Diário, preservando cores aplicadas manualmente em trechos específicos ao buscar, salvar, reabrir e copiar/colar.
- **Menu de Contexto do Botão Direito:** restaurado integralmente o menu de contexto temático no editor (Desfazer, Refazer, Recortar, Copiar, Copiar Tudo, Colar, Inserir Imagem, MAIÚSCULO/minúsculo, XML/SQL, Limpar Cores, Localizar, Selecionar Tudo e Corretor Ortográfico).

---

## [2.0.0] - 2026-12-25 (Primeira Versão Oficial em C# / .NET 10 / WPF)

### Added
- **Versão Oficial em C# (.NET 10 LTS / WPF) — Anotações Inteligente**:
  - Transição definitiva da aplicação para C# com arquitetura em camadas (`Domain`, `Application`, `Infrastructure`, `Desktop`, `Tests`), totalmente independente de Python e Visual Studio.
  - Identidade oficial **Anotações Inteligente** aplicada ao executável (`AnotacoesInteligente.exe`), metadados de processo Windows, barra de título, login, configurações, notificações Toast, logs e documentação.
  - Publicação **Self-Contained (`win-x64`)** em `C#\publish\Windows\AnotacoesInteligente.exe` e pacote ZIP completo de distribuição (`AnotacoesInteligente-v2.0.0-win-x64.zip`).
  - Pasta de dados de produção independente da pasta do executável (`%LOCALAPPDATA%\DiarioAnotacoes\`), garantindo que futuras atualizações nunca sobrescrevam anotações, imagens ou configurações.
  - Ferramenta de migração e validação (`DatabaseMigrationTool`) com backup prévio WAL-safe, verificação `PRAGMA integrity_check`/`foreign_key_check`, auditoria de todas as 16 tabelas + FTS5 e conferência SHA-256 das imagens.
- **Novo Mecanismo de Pesquisa Avançada (SQLite FTS5 Trigram + Assíncrono)**:
  - Interpretador inteligente com modo automático e seleção manual para **Todos os termos (`AND`)**, **Qualquer termo (`OR`)**, **Sequência com curinga (`%`)**, **Frase exata (`"..."`)** e **Exclusão (`-`)**.
  - Normalização sem acentos e *case-insensitive*, busca por prefixos, filtro por **Pasta** (incluindo subpastas e respeitando pastas ignoradas), botão de ajuda `?` com exemplos clicáveis, debounce, cancelamento assíncrono, sincronização incremental do índice FTS5 e fallback seguro sem FTS5.
- **Editor de Texto Rico Completo**:
  - Negrito, itálico, sublinhado, tachado, família/tamanho de fonte, **cor do texto** (`color:#RRGGBB` com paleta rápida + seletor personalizado), listas multiníveis (6 níveis), **recuo de parágrafos comuns** (`indents`), **espaçamento entre linhas** (1,0 / 1,15 / 1,5 / 2,0 / 2,5 / 3,0 / Personalizado), formatador SQL Oracle/XML, corretor ortográfico Windows (`ISpellChecker`) + `Ctrl+Space` e busca interna (`Ctrl+F` / `F3`).
  - Imagens inline com deduplicação SHA-256, arraste interno, visualizador com zoom, diálogo de propriedades (`ImagePropertiesDialog`) e clipboard multi-formato (Word/HTML/PNG).
- **Organização, Tarefas, Calendário, Importação, Segurança e Backup**:
  - Arrastar e soltar (**Drag & Drop**) notas entre pastas preservando ID, conteúdo, imagens e vínculos.
  - **Agendamentos & Tarefas** abrindo na visão **`Em aberto`** (ocultando concluídas, mantendo acesso imediato via KPIs e abas), histórico *append-only*, 4 tipos de lembretes e notificações Toast nativas do Windows.
  - **Calendário Unificado** (notas, agendamentos e tarefas) com grade mensal e preview rico.
  - Importação offline (`.txt`, `.docx`, `.doc`, `.rtf`, `.sql`, `.xml`, `.bat`), 11 temas + 7 cores WCAG + 3 fontes + foto de perfil circular + barras de rolagem minimalistas + backup incremental WAL-safe em 2 fases com retenção semanal e restauração validada.
