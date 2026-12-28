# Anotações Inteligente

> **Versão Oficial Atual:** **Anotações Inteligente `2.0.1`** — desenvolvida em **C# / .NET 10 LTS / WPF** (pasta [`C#/`](C#/)).  
> **Versão Anterior (Histórico):** A implementação original em Python (série `1.x` até `1.12.0`, anteriormente denominada *DailyNotes / Diário de Anotações*) permanece preservada em [`python/`](python/) apenas como referência histórica e **não recebe mais atualizações funcionais**.

Aplicativo desktop Windows moderno e rápido para gerenciamento diário de anotações, organização hierárquica em pastas, editor de texto rico com imagens, pesquisa avançada instantânea, agendamentos/tarefas com notificações nativas e calendário unificado.

---

## Tecnologia Principal e Banco de Dados

- **Linguagem e Plataforma:** C# / **.NET 10 LTS** / **WPF** (MVVM com `CommunityToolkit.Mvvm` + Injeção de Dependência + Serilog).
- **Banco de Dados:** **SQLite** em modo **WAL** com **Dapper** e busca de texto completo **FTS5 Trigram** (indexação automática em tempo real + sincronização incremental + fallback seguro).
- **Segurança:** Autenticação `Argon2id` (com fallback `PBKDF2-HMAC-SHA256`), `HMAC-SHA256` para CPF, proteção local via **Windows DPAPI** e rotina de backup online WAL-safe.
- **Independência:** Publicação **Self-Contained (`win-x64`)** — não exige Python, Visual Studio ou .NET Runtime pré-instalados para executar no Windows.

---

## Principais Funcionalidades

- **Diário do Dia & Notas em Pastas**: organização por pastas e subpastas ilimitadas, **Drag & Drop** de notas entre pastas (preservando ID, conteúdo, imagens e vínculos), autosave assíncrono e navegação rápida entre datas e notas.
- **Editor de Texto Rico**: negrito, itálico, sublinhado, tachado, fontes e tamanhos por trecho, **cor do texto** (paleta rápida + seletor personalizado), listas multiníveis (numeradas e com marcadores), **recuos** em listas e parágrafos comuns, **espaçamento entre linhas** (1,0 / 1,15 / 1,5 / 2,0 / 2,5 / 3,0 / Personalizado), formatador SQL Oracle e XML, corretor ortográfico nativo do Windows (`ISpellChecker`) + dicionário personalizado e busca interna (`Ctrl+F` / `F3`).
- **Imagens Inline**: inserção por arquivo/colagem, deduplicação SHA-256, arraste interno na nota, visualizador com zoom, edição de propriedades (dimensões, alinhamento, moldura/legenda) e cópia rica compatível com Word/HTML.
- **Pesquisa Avançada Inteligente (FTS5 Trigram)**: modo automático e manual suportando **Todos os termos (`AND`)**, **Qualquer termo (`OR`)**, **Sequência com curinga (`%`)**, **Frase exata (`"..."`)**, **Exclusão (`-`)**, busca sem acentos/maiúsculas, busca por prefixos, filtro por **Pasta** (com respeito a pastas ignoradas), período/data e exportação CSV.
- **Agendamentos & Tarefas**: abre diretamente na visão **Em aberto** (ocultando tarefas concluídas), histórico cronológico imutável (*append-only*), 4 tipos de lembretes, notificações Toast do Windows e integração com o **Calendário Unificado**.
- **Personalização & Backup**: 11 temas oficiais + 7 cores personalizáveis (validação WCAG), 3 grupos de fontes, foto de perfil circular, menu lateral recolhível persistente, importação multi-formato (`.txt`, `.docx`, `.doc`, `.rtf`, `.sql`, `.xml`, `.bat`) e backup incremental WAL-safe com retenção semanal e restauração validada.

---

## Estrutura do Repositório

```text
DailyNotes/ (Anotações Inteligente)
├── C#/                              # PROJETO OFICIAL (Desenvolvimento e Produção em C#)
│   ├── src/
│   │   ├── DailyNotes.Domain/       # Entidades, enums e regras puras de domínio
│   │   ├── DailyNotes.Application/  # Casos de uso, serviços, editor rico e importadores
│   │   ├── DailyNotes.Infrastructure/ # SQLite/Dapper, FTS5, segurança, backup e Windows APIs
│   │   └── DailyNotes.Desktop/      # Interface WPF + MVVM (gera AnotacoesInteligente.exe)
│   ├── tests/
│   │   └── DailyNotes.Tests/        # Suíte automatizada xUnit + FluentAssertions (144 testes)
│   ├── docs/                        # Documentação de arquitetura, produção e auditoria
│   ├── scripts/                     # Script oficial de build e publicação self-contained
│   ├── publish/                     # [Local / Git-ignored] Saída de distribuição Windows/
│   ├── VERSION                      # Versão oficial atual (2.0.1)
│   ├── CHANGELOG.md                 # Histórico da versão C#
│   └── README.md                    # Documentação técnica detalhada da solução C#
├── python/                          # [HISTÓRICO CONGELADO] Versão anterior em Python (1.x)
├── backups/                         # [Local / Git-ignored] Backups locais de segurança
├── README.md                        # Este documento
├── CHANGELOG.md                     # Histórico oficial de versões
└── .gitignore                       # Proteção contra versionamento de dados pessoais e binários
```

---

## Requisitos para Execução

- **Usuário final (executável publicado):** Windows 10 ou Windows 11 (64 bits) — **não requer** Visual Studio, Python ou instalação manual do .NET Runtime.
- **Desenvolvimento / Compilação:** Windows 10/11 (x64) + **.NET 10 SDK**.

### Armazenamento de Dados
Em produção, o aplicativo armazena seus dados em **`%LOCALAPPDATA%\DiarioAnotacoes\`** (`data\diario.db`, `images\`, `logs\`), de forma totalmente independente da pasta do executável — permitindo atualizar o `AnotacoesInteligente.exe` sem nunca sobrescrever anotações, imagens ou configurações existentes.

---

## Como Compilar e Gerar os Executáveis

```powershell
cd C#

# Compilar e executar toda a suíte de testes (Release)
dotnet test DailyNotes.sln -c Release

# Gerar publicação oficial Self-Contained (Windows x64) + pacote ZIP
.\scripts\publish-release.ps1
```

Os arquivos prontos para distribuição serão gerados em:
- Pasta executável completa: `C#\publish\Windows\AnotacoesInteligente.exe` (com todas as DLLs e recursos necessários).
- Pacote compactado para distribuição/Release: `C#\publish\AnotacoesInteligente-v2.0.1-win-x64.zip`.
- Instalador executável único (atualização 1-clique): `C#\publish\AnotacoesInteligente_Setup_v2.0.1.exe`.

---

## Histórico de Versões

- **`2.0.1` (2026-12-28) — Estabilização e Correções Gerais:** correções no botão Salvar, auto-salvamento do título, vinculação de pasta em novas notas, persistência de `TAB` (preservando listas multiníveis), leitor da Pesquisa Avançada (abertura no início + botão Copiar), atualização imediata na importação de notas, cores personalizadas do texto e restauração do menu de contexto do botão direito.
- **`2.0.0` (2026-12-25) — Anotações Inteligente (C# / .NET 10 / WPF):** primeira versão oficial em C#, substituindo definitivamente a geração anterior em Python (`1.x`). Consulte o [CHANGELOG.md](CHANGELOG.md) para detalhes completos.
- **Geração anterior em Python (`1.1.0` a `1.12.0`):** preservada em [`python/CHANGELOG.md`](python/CHANGELOG.md).
