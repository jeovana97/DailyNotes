# Anotações Inteligente (v2.0.1 — Versão Oficial em C# / .NET 10 / WPF)

> **Identidade Oficial:** **Anotações Inteligente** *(anteriormente denominado DailyNotes / Diário de Anotações)*.  
> **Projeto Oficial de Produção:** Esta pasta (`C#/`) é a versão oficial de desenvolvimento e produção. A versão anterior em Python (`../python/`) foi **descontinuada** e permanece preservada apenas como arquivo histórico de consulta, sem qualquer dependência em tempo de execução.

Aplicativo desktop Windows de alta performance construído em **C#**, **.NET 10 LTS**, **WPF**, **MVVM (`CommunityToolkit.Mvvm`)**, **SQLite WAL + FTS5 Trigram + Dapper**, **Injeção de Dependência** e **Serilog**, totalmente independente de Python e Visual Studio.

---

## Estrutura da Solução

- `src/DailyNotes.Domain` — Entidades, enums, value objects e regras puras de domínio (zero dependências externas).
- `src/DailyNotes.Application` — Serviços de casos de uso, interfaces, DTOs, codec de formatação rica, listas multiníveis, formatador SQL Oracle/XML e importadores offline.
- `src/DailyNotes.Infrastructure` — Acesso SQLite/Dapper, inicialização incremental, FTS5 Trigram, criptografia Argon2id/PBKDF2/HMAC-CPF/DPAPI, backup incremental WAL-safe, ferramenta de migração validada e integrações Windows.
- `src/DailyNotes.Desktop` — Interface WPF + MVVM (gera **`AnotacoesInteligente.exe`**), temas dinâmicos (11 temas + cores personalizadas), editor rico completo, telas e diálogos.
- `tests/DailyNotes.Tests` — Suíte automatizada (xUnit + FluentAssertions) cobrindo domínio, segurança, SQLite/FTS5, editor rico, migração e homologação de produção.
- `docs/` — Documentação de [Arquitetura e Produção](docs/ARQUITETURA_E_PRODUCAO.md) e [Auditoria da Migração](docs/AUDITORIA_MIGRACAO.md).
- `scripts/` — Script oficial de build e publicação self-contained ([publish-release.ps1](scripts/publish-release.ps1)).

---

## Armazenamento de Dados (Independente do Executável)

- **Produção (`Release`)**: todos os dados ficam em `%LOCALAPPDATA%\DiarioAnotacoes\` (`data\diario.db`, `images\`, `logs\`), garantindo que atualizações na pasta do executável **nunca sobrescrevam** anotações, imagens ou configurações do usuário.
  - Suporta override opcional via variável de ambiente `DAILYNOTES_DATA_DIR` ou arquivo marcador `portable.mode` ao lado do executável.
- **Desenvolvimento (`Debug`)**: utiliza exclusivamente a base isolada `dev-data\data\diario.db` (com badge visual **🧪 Base de Testes**), com trava permanente impedindo gravação no banco legado em `python\data\diario.db`.

---

## Como Compilar, Testar e Publicar

```powershell
cd C#

# Compilar e executar toda a suíte de testes
dotnet test DailyNotes.sln -c Release

# Gerar publicação oficial self-contained (Windows x64) + ZIP
.\scripts\publish-release.ps1
```

Saída gerada:
- Pasta executável completa: `publish\Windows\AnotacoesInteligente.exe`
- Pacote ZIP para distribuição / GitHub Release: `publish\AnotacoesInteligente-v2.0.1-win-x64.zip`
- Instalador único: `publish\AnotacoesInteligente_Setup_v2.0.1.exe`

---

## Versionamento

Este projeto adota **Semantic Versioning (`MAJOR.MINOR.PATCH`)** controlado por `VERSION`, `Directory.Build.props` e [CHANGELOG.md](CHANGELOG.md):
- `2.0.0` — Primeira versão oficial de produção do **Anotações Inteligente** em C# / .NET 10 (sucedendo a geração `1.x` em Python).
- `2.0.x` — Correções e melhorias.
- `2.x.0` — Novas funcionalidades retrocompatíveis.
