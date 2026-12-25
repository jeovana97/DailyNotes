# Arquitetura, Produção, Atualização e Versionamento — Anotações Inteligente (C#)

> **Nome Oficial:** **Anotações Inteligente** *(anteriormente denominado DailyNotes / Diário de Anotações)*  
> **Versão Oficial:** `2.0.0` (C# / .NET 10 LTS / WPF) — Executável `AnotacoesInteligente.exe`  
> **Status da Versão Python (`python/`):** Descontinuada — mantida exclusivamente como arquivo histórico somente leitura.

---

## 1. Estrutura Oficial do Projeto

```text
D:\Projetos\DailyNotes\
├── C#\                                      # PROJETO OFICIAL (Desenvolvimento e Produção)
│   ├── src\
│   │   ├── DailyNotes.Domain\               # Entidades, enums, regras puras (zero dependências externas)
│   │   ├── DailyNotes.Application\          # Casos de uso, serviços, contratos, editor rico e importadores
│   │   ├── DailyNotes.Infrastructure\       # SQLite/Dapper, FTS5, Argon2/DPAPI, backup, migração, Windows APIs
│   │   └── DailyNotes.Desktop\              # Interface WPF + MVVM, temas dinâmicos, telas e diálogos
│   ├── tests\
│   │   └── DailyNotes.Tests\                # Suíte xUnit + FluentAssertions (unitários, integração SQLite, STA WPF)
│   ├── docs\                                # Documentação técnica, produção e auditoria de migração
│   ├── scripts\                             # Scripts de build e publicação self-contained
│   ├── dev-data\                            # [Git-ignored] Banco isolado exclusivo para desenvolvimento (Debug)
│   ├── publish\                             # [Git-ignored] Artefatos publicados para produção (Release)
│   ├── VERSION                              # Fonte única da versão SemVer
│   ├── CHANGELOG.md                         # Histórico oficial de versões
│   └── README.md                            # Guia principal
├── backups\                                 # Backups preventivos pré-migração e cópias de segurança externas
└── python\                                  # [LEGADO CONGELADO] Referência histórica — não modificar nem executar em produção
```

---

## 2. Separação entre Executável e Dados do Usuário

Para garantir que atualizações do aplicativo **nunca sobrescrevam** o banco de dados, imagens ou logs do usuário, o `AppPaths` (`DailyNotes.Infrastructure\Configuration\AppPaths.cs`) aplica a seguinte política:

| Modo | Pasta do Executável | Pasta de Dados | Banco SQLite | Imagens | Logs |
|---|---|---|---|---|---|
| **Produção (`Release`)** | Qualquer pasta (ex.: `C:\Program Files\AnotacoesInteligente\` ou `publish\...`) | `%LOCALAPPDATA%\DiarioAnotacoes\` *(preservada p/ compatibilidade)* | `%LOCALAPPDATA%\DiarioAnotacoes\data\diario.db` | `%LOCALAPPDATA%\DiarioAnotacoes\images\` | `%LOCALAPPDATA%\DiarioAnotacoes\logs\` |
| **Desenvolvimento (`Debug`)** | `src\DailyNotes.Desktop\bin\Debug\...` | `C#\dev-data\` *(badge `🧪 Base de Testes`)* | `C#\dev-data\data\diario.db` | `C#\dev-data\images\` | `C#\dev-data\logs\` |

### Overrides Opcionais (Produção)
1. **Variável de ambiente `DAILYNOTES_DATA_DIR`**: redireciona toda a raiz de dados (`data\`, `images\`, `logs\`) para o caminho especificado.
2. **Modo portátil explícito**: criar um arquivo vazio `portable.mode` ao lado de `AnotacoesInteligente.exe` faz a aplicação usar `data\`, `images\` e `logs\` no diretório do executável (se gravável).
3. **Trava de segurança permanente**: o `AppPaths` bloqueia por código qualquer tentativa de abrir diretamente `python\data\diario.db` para escrita.

---

## 3. Independência Total de Python e Visual Studio

- A publicação oficial utiliza `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true`.
- Todos os binários do .NET 10, WPF, SQLite (`e_sqlite3.dll`) e bibliotecas criptográficas são empacotados na pasta publicada.
- Não requer Python instalado, não executa scripts `.py` e não exige Visual Studio ou .NET Runtime pré-instalados na máquina Windows x64 de destino.

---

## 4. Processo de Publicação e Atualização Segura

### Gerar Nova Release
1. Atualizar a versão em `C#\VERSION` e `C#\Directory.Build.props` seguindo **SemVer**.
2. Documentar as mudanças em `C#\CHANGELOG.md`.
3. Executar:
   ```powershell
   cd D:\Projetos\DailyNotes\C#
   .\scripts\publish-release.ps1
   ```
4. Os artefatos prontos são gerados em `C#\publish\Windows\AnotacoesInteligente.exe` e `C#\publish\AnotacoesInteligente-v<VERSÃO>-win-x64.zip`.

### Atualizar uma Instalação Existente (Sem Perda de Dados)
1. Fechar o aplicativo **Anotações Inteligente**.
2. *(Recomendado)* Executar um backup manual pela aba **Configurações → Backup e Restauração** ou aguardar o backup automático diário.
3. Substituir exclusivamente os arquivos da **pasta do executável** pelos arquivos da nova pasta publicada.
4. Abrir o novo `AnotacoesInteligente.exe`:
   - O aplicativo reconecta automaticamente em `%LOCALAPPDATA%\DiarioAnotacoes\data\diario.db`.
   - O `DatabaseInitializer` executa apenas migrações incrementais não destrutivas (`ALTER TABLE ... ADD COLUMN`, sincronização incremental FTS5 Trigram), preservando integralmente notas, formatações, imagens, histórico, tarefas, agendamentos e configurações.

---

## 5. Backup, Segurança e Integridade

- **SQLite WAL + Online Backup API**: evita corrupção mesmo em fechamento inesperado; backups usam `SqliteConnection.BackupDatabase()` (100% WAL-safe).
- **Backup Incremental de Imagens em 2 Fases**: copia apenas imagens novas/modificadas com verificação SHA-256 e `.backup_manifest.json`, preservando as imagens referenciadas por todos os backups `.db` retidos na janela semanal (7 dias).
- **Restauração Segura**: valida integridade do backup e presença de todas as imagens antes de tocar no banco ativo, gera cópia preventiva `.safety_3.bak`, restaura via Online Backup API e revalida o banco.
- **Migração Auditada (`DatabaseMigrationTool`)**: antes de migrar qualquer base antiga, cria backup completo validado, migra de forma não destrutiva e audita as 16 tabelas + FTS5 + SHA-256 de todas as imagens.
- **Logs Estruturados**: gravados em `logs\anotacoes-inteligente-YYYYMMDD.log` via Serilog (retenção de 14 dias), sem registrar senhas ou CPFs.

---

## 6. Controle de Versões (SemVer)

Adotamos [Semantic Versioning 2.0.0](https://semver.org/):
- **MAJOR (`X.0.0`)**: mudanças estruturais ou incompatíveis (`2.0.0` marca a transição definitiva de Python `1.x` para a primeira versão oficial do **Anotações Inteligente** em C#/.NET 10).
- **MINOR (`2.X.0`)**: novas funcionalidades retrocompatíveis.
- **PATCH (`2.0.X`)**: correções de bugs, ajustes visuais e melhorias de desempenho.

### Política de Descontinuação da Versão Python
- Todo desenvolvimento novo, correção ou melhoria acontece **exclusivamente em `D:\Projetos\DailyNotes\C#\`**.
- A pasta `D:\Projetos\DailyNotes\python\` permanece intacta e somente leitura como registro histórico.
