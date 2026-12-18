# Anotações Inteligente 📓

**Versão atual:** `1.12.0`

O **Anotações Inteligente** é um sistema desktop completo para Windows, desenvolvido em **Python** e **CustomTkinter**, projetado para centralizar, organizar e consultar tanto **anotações diárias por data** quanto **notas técnicas/permanentes organizadas em pastas e subpastas**.

Substitui dezenas de arquivos `.txt` soltos por uma base de dados **SQLite** rápida, segura e indexada, oferecendo pesquisa instantânea insensível a maiúsculas e acentuação, corretor ortográfico nativo do Windows com dicionário gerenciável, backup automático agendado e assistente de instalação próprio para Windows.

---

## 🌟 Visão Geral do Sistema e Funcionalidades

### 1. 📝 Diário do Dia
- **Registro Diário Organizado:** Uma anotação centralizada para cada data do calendário por usuário, evitando arquivos duplicados.
- **Navegação Rápida:** Botões **◀ Anterior**, **📅 Hoje** e **Próximo ▶** para alternar rapidamente entre os dias.
- **Salvamento Manual e Automático:** Botão **💾 Salvar (Ctrl+S)** e chave de **Salvamento Automático** após segundos de inatividade, com indicador de status em tempo real (`🟢 Salvo`, `⚪ Alterações não salvas *`).
- **Formatação de Texto (Fonte, Tamanho, Negrito, Itálico, Sublinhado, Riscado, Listas Multiníveis, MAIÚSCULO, minúsculo, XML e SQL Profissional com Cores):**
  - **Fonte, Tamanho e Estilos (`B`, `I`, `U`, `S`):** Selecione a família da fonte, o tamanho e combine **Negrito (`Ctrl+B`)**, **Itálico (`Ctrl+I`)**, **Sublinhado (`Ctrl+U`)** e **Riscado** sobre trechos selecionados ou no texto inteiro, com persistência automática sem afetar a pesquisa FTS5 ou a exportação, e suporte completo a **Desfazer (`Ctrl+Z`) / Refazer (`Ctrl+Y`)** para todas as edições e botões de ação.
  - **Listas Multiníveis (Numeradas e Marcadores):** Crie hierarquias automáticas (`1.`, `1.1.`, `1.1.1.`, `1.2.`, `2.` ou marcadores `•`, `◦`, `▪`, `▫`) utilizando **`Tab`**, **`Shift + Tab`**, **`Enter`**, **`Shift + Enter`** e controles visuais da barra de ferramentas, com renumeração automática e preservação em cópia/colagem.
  - **🔠 MAIÚSCULO** e **🔡 minúsculo:** Selecione qualquer trecho no texto (ou no título da nota) e converta instantaneamente para letras maiúsculas ou minúsculas.
  - **</> XML (Cor)** e **🗄️ SQL:** Formata e indenta tags XML ou comandos SQL (com análise léxica/sintática real voltada a **Oracle SQL**, alinhamento vertical de `SELECT`/`FROM`/`WHERE`/`JOIN`/`GROUP BY`/`ORDER BY`/subconsultas, preservação de funções Oracle como `DECODE`, `NVL`, `NVL2`, `TO_DATE`, `TRUNC`, fonte monoespaçada `Consolas` persistente e **auto-identação SQL automática ao pressionar `Enter`**) com destaque de sintaxe colorido.
- **Colagem Inteligente e Imagens Inline (`🖼️`):**
  - Insira imagens do computador ou cole prints da área de transferência diretamente no corpo das notas (no **Diário do Dia**, em **Notas & Pastas** e nas janelas de leitura/edição), respeitando a posição exata no texto, com miniatura nítida, visualização ampliada com zoom, exclusão durante edição e suporte completo a `Ctrl+Z`/`Ctrl+Y`.
  - Os arquivos de imagem ficam armazenados na pasta dedicada `images/` na raiz do aplicativo (com caminhos relativos portáteis e deduplicação SHA-256), mantendo o banco SQLite leve.
  - **Copiar e Transferir Texto + Imagens (`Ctrl+C` / `Ctrl+X` / `Ctrl+V`):** Preserve textos, formatação rica e imagens nas posições exatas ao copiar tanto entre notas do aplicativo quanto para **Microsoft Word**, **navegadores** e **editores web** (via `Rich Text Format`, `HTML Format` com imagens embutidas em Base64, `CF_DIB` e `PNG`, sem depender de caminhos locais).
  - Ao colar qualquer texto (`Ctrl+V` ou menu do botão direito **📄 Colar**), o cursor é posicionado automaticamente no final do texto e a tela rola para exibir a última informação colada.
- **Pesquisa Rápida na Nota (`Ctrl + F`):** Pressione **`Ctrl + F`** dentro da nota aberta para localizar palavras ou trechos específicos com destaque visual em tempo real, contador de resultados e navegação entre ocorrências (`Enter`, `Shift+Enter`, `F3`, `Shift+F3`, `Esc`), sem interferir na Pesquisa Avançada.
- **Corretor Ortográfico Nativo do Windows (pt-BR) e Atalhos Rápidos (`Ctrl+Space` e `F5`):**
  - Sublinha em vermelho palavras não reconhecidas em tempo real.
  - Ao clicar com o **botão direito** sobre uma palavra sublinhada, exibe sugestões de correção imediatas do Windows, opção de **➕ Adicionar ao Dicionário** ou **👁️ Ignorar**.
  - **`Ctrl + Space`:** Exibe uma lista interativa de sugestões de palavras para substituição na posição do cursor, permitindo selecionar a opção desejada ou confirmar com **`Enter`** (compatível com `Ctrl+Z`).
  - **`F5`:** Insere automaticamente a data e hora atual (`DD/MM/AAAA HH:MM`) na posição do cursor.

### 2. 🗂️ Notas & Pastas (Notas sem Vínculo com Datas)
- **Organização Livre por Assunto:** Ideal para guardar scripts SQL, senhas, leiautes XML, procedimentos, links úteis e anotações de referência permanente.
- **Pastas e Subpastas Ilimitadas com "Ignorar na Pesquisa":** Crie pastas principais e subpastas aninhadas, renomeie, mova (preservando a hierarquia e identificando cada pasta pelo seu ID, inclusive quando houver nomes iguais em diferentes níveis) ou exclua pastas facilmente. Pelo menu de contexto (botão direito / `⋯`), ative ou desative **"Ignorar na Pesquisa"** por pasta (com identificação visual `🚫`, escolha de aplicar somente à pasta ou também às subpastas, e preservação em backup/restauração) para desconsiderar suas notas na Pesquisa Avançada sem bloquear o acesso normal.
- **Formatação Rica, Cores XML/SQL, Conversão de Caixa e Atalhos:** Barra de ferramentas integrada com seletores de **Fonte** e **Tamanho**, botões **Negrito (`B`)**, **Itálico (`I`)**, **Sublinhado (`U`)**, **Riscado (`S`)**, **🔠 MAIÚSCULO**, **🔡 minúsculo**, **</> XML (Cor)**, **🗄️ SQL (Cor)** e **🎨 Limpar Cor**, atalhos **`Ctrl+F`** (pesquisa rápida na nota), **`F5`** (data/hora) e **`Ctrl+Space`** (lista de sugestões ortográficas), histórico unificado de **Desfazer (`Ctrl+Z`) / Refazer (`Ctrl+Y`)** e detecção automática de cores ao abrir notas com XML ou SQL.
- **Importação Direta para Pastas:** Botão **📥 Importar** para importar arquivos `.txt`, `.doc`, `.docx`, `.sql`, `.xml` e `.bat` com qualquer nome (sem precisar de formato de data), perguntando em qual pasta deseja colocar a nota ou permitindo criar uma nova pasta na hora.
- **Mover Nota de Pasta:** Mova qualquer nota entre pastas pelo seletor no topo do editor, pelo botão **📂 Mover** ou pelo menu de opções (`⋯` / clique direito na nota).
- **Pesquisa Exclusiva por Nome da Nota:** Possui barra de busca própria no topo da árvore lateral que filtra instantaneamente pelo título da nota (mantendo essas notas isoladas da Pesquisa Avançada do Diário).

### 3. ✅ Agendamentos & Tarefas (Gerenciador Estilo Microsoft To Do)
- **Cadastro Completo de Tarefas:** Cadastre atividades com **Título**, **Descrição inicial**, **Data de início**, **Data prevista**, **Horário (opcional)**, **Prioridade** (Baixa, Média, Alta, Urgente), **Status** (Pendente, Em andamento, Concluída, Cancelada), **Categoria** e **Lembretes**, com máscaras automáticas padronizadas de data (`DD/MM/AAAA`) e horário (`HH:MM`), atalhos de preenchimento rápido em todos os campos de data (`A` amanhã, `O` ontem, `H` hoje, `I` início do mês, `F` fim do mês, `Q` 01/01, `W` 31/12) e validação estrita em todo o aplicativo.
- **Histórico Cronológico de Andamento (Adaptativo, Copiável e Protegido):** Registre atualizações e observações ao longo da execução dentro de cada tarefa, preservando todos os registros anteriores com data, horário e status no momento. Cada item do histórico adapta sua altura ao tamanho do texto e permite selecionar/copiar o conteúdo; além disso, o botão dedicado **`📜 Histórico`** em cada card abre uma tela cronológica estritamente em modo **🔒 Somente visualização** (sem permitir edição ou exclusão dos registros).
- **Painel de Produtividade, Grid Adaptativo e Tela Dedicada de Detalhes:** Indicadores clicáveis (*Pendentes*, *Em andamento*, *Concluídas*, *Atrasadas*, *Para hoje*), **8 abas de visualização**, destaque das tarefas do dia, pesquisa por título/descrição/andamento, filtros por período/status/prioridade, ordenação por 4 critérios e grid em largura total que adapta o tamanho dos campos ao conteúdo da tarefa exibindo a **última anotação registrada**. Ao clicar em uma tarefa (ou em **`🔍 Detalhes`**), abre-se uma nova janela dedicada com as **Informações Gerais** em modo **🔒 Somente visualização**, opções de edição/ações e o histórico completo.
- **Notificações Nativas do Windows (Toast) Vinculadas às Tarefas:** Suporte a lembrete em data/horário específicos (com repetição), aviso no dia do vencimento, aviso antecipado e lembrete diário de tarefa atrasada (sem repetições indevidas), com botões de ação direta para abrir a tarefa ou adiar o aviso.

### 4. 🔍 Pesquisa Avançada de Alta Performance (Diário, Pastas e Arquivos)
- **Busca Instantânea Unificada com SQLite FTS5 Trigram:** Localiza rapidamente qualquer palavra, trecho ou substring no **Diário**, em **Pastas e Arquivos** ou em ambos simultaneamente com paginação progressiva, ignorando diferenças entre maiúsculas/minúsculas e acentuação (ex: buscar `sessao` encontra `sessão`).
- **Identificação de Origem e Navegação `F3`:** Cada resultado exibe claramente se pertence ao **📔 Diário** ou a **📁 Pasta & Arquivos** (com caminho da pasta e título). Ao abrir o documento, todas as palavras-chave ficam destacadas e é possível navegar entre as ocorrências usando **`F3`** (próxima) e **`Shift+F3`** (anterior).
- **Filtros Combinados:** Filtre por **Escopo**, **Data Inicial**, **Data Final**, **Data Exata**, **Ordenação** (mais recentes ou mais antigas) e **Usuário** (para administradores com permissão).
- **Janela de Visualização (Somente Leitura) com Opção de Edição:**
  - Ao clicar em **📖 Abrir Anotação (Leitura)** ou dar duplo clique em qualquer resultado (seja do **Diário** ou de **Pastas & Arquivos**), o sistema abre uma janela dedicada em modo **🔒 Somente Leitura** com os termos destacados, pesquisa rápida (`Ctrl+F`) e navegação `F3`/`Shift+F3`.
  - Caso deseje alterar a anotação, basta clicar em **✏️ Editar Nota** na própria janela ou abrir diretamente no **Diário do Dia** / em **Notas & Pastas**.
- **Exportação para Excel (CSV):** Exporte a lista de resultados filtrados para um arquivo `.csv` (UTF-8 com BOM), incluindo a origem (`Diário` ou `Pasta e Arquivos`) e o caminho/título.

### 5. 📅 Histórico & Calendário Unificado
- **Visão Centralizada da Rotina (Notas, Agendamentos e Tarefas):** Exibe simultaneamente no calendário mensal as **Notas do Diário**, os **Agendamentos** e as **Tarefas** em suas respectivas datas, com diferenciação visual clara por tipo, filtros rápidos (*Todos*, *Notas*, *Agendamentos*, *Tarefas*), destaque do dia atual e modal completo para datas com muitos registros.
- **Abertura Direta e Atualização Automática:** Clique em uma nota para abrir a anotação, em uma tarefa para abrir seus detalhes/histórico/andamento ou em um agendamento para visualizar/editar, com sincronização automática do calendário após qualquer criação, edição, conclusão ou exclusão.
- **Navegação Direta por Data e Integração Total com os 11 Temas:** Clique no cabeçalho do mês/ano para digitar qualquer data (`DD/MM/AAAA`, `MM/AAAA` ou ano) e acompanhe a atualização imediata de todas as cores, bordas, textos, seleções e diálogos conforme o tema ou personalização escolhida.

### 6. 📥 Importar (`.txt`, `.doc`, `.docx`, `.sql`, `.xml`, `.bat`)
- **Suporte Multi-formato sem Exigir Data no Nome:** Importa um ou vários arquivos (ou uma pasta inteira do computador) nos formatos **`.txt`**, **`.doc`**, **`.docx`** (OOXML, OLE2, RTF, Word XML, HTML/MHTML), **`.sql`**, **`.xml`** e **`.bat`**, usando o nome do arquivo como título da nota e detectando automaticamente formato e codificação (`UTF-8`, `ANSI/Windows-1252`, `ISO-8859-1`).
- **Escolha ou Criação de Pasta na Hora:** Ao iniciar a importação, o sistema pergunta em qual pasta deseja colocar a(s) nota(s) ou permite **criar uma nova pasta/subpasta** imediatamente na mesma janela.
- **Tratamento de Conflitos:** Escolha entre **Ignorar**, **Substituir** ou **Mesclar (Anexar)** caso já exista uma nota com o mesmo nome na pasta escolhida.
- **Histórico do Último TXT Importado:** Exibe no topo da tela um card destacando o **📄 Último TXT Importado** (nome do arquivo, pasta de destino e data/hora da importação), com botão rápido **🗂️ Abrir em Notas & Pastas**.

### 7. ⚙️ Configurações, Personalização, Backup e Dicionário Ortográfico
- **🎨 Personalização Completa (Temas, Cores, Fontes e Foto de Perfil):**
  - **11 Temas Disponíveis:** *Claro (padrão)*, *Escuro*, *Azul*, *Roxo*, *Lilás*, *Rosa*, *Vermelho*, *Amarelo*, *Laranja*, *Verde* e *Personalizado*, com painel de **pré-visualização instantânea** antes de aplicar ou salvar.
  - **Cores Personalizadas:** Personalize individualmente fundo da janela, painéis, menus, botões, textos, destaque/seleção e bordas/divisórias com seletor nativo de cores ou HEX.
  - **Fontes e Textos:** Escolha entre as fontes instaladas no Windows (Arial, Calibri, Segoe UI, Verdana e outras), definindo família, tamanho e estilo (*Normal* ou *Negrito*) para a fonte geral do aplicativo, fonte/tamanho da área de anotações e tamanho dos menus/botões.
  - **Foto de Perfil:** Adicione, substitua ou remova sua foto de perfil (JPG, JPEG ou PNG) com exibição circular na área de identificação do usuário (ou avatar padrão com iniciais), armazenando apenas o caminho sem duplicação de arquivos.
  - **Persistência no SQLite (`CONFIGURACOES`):** Preferências salvas por usuário sem duplicidade, carregadas automaticamente ao abrir o aplicativo, com botões **Pré-visualizar**, **Aplicar**, **Salvar Configurações**, **Restaurar Padrão** (apenas visual, sem apagar anotações) e **Cancelar**.
- **🛡️ Cópia de Segurança Manual e Automática (`.db` + Imagens Incrementais):**
  - **Backup Manual e Incremental de Imagens:** Gera a qualquer momento uma cópia íntegra do banco SQLite (`conn.backup()`) acompanhada de **backup incremental da pasta `images/`** em duas fases: copia somente imagens novas ou modificadas, não recopia arquivos inalterados e sincroniza exclusões com segurança somente após a conclusão bem-sucedida do backup.
  - **⏰ Configuração de Backup Automático:**
    - Ative o agendamento automático escolhendo o **📁 Local para salvar o arquivo**, a **📅 Data do Backup** e o **🕒 Horário do Backup (`HH:MM`)**, com opção de **Repetir diariamente neste horário**.
    - O sistema monitora o agendamento em segundo plano e gera automaticamente o arquivo `.db` (com sincronização incremental das imagens) na pasta configurada, exibindo o registro do último backup gerado.
- **🔄 Restauração Segura:** Valida o arquivo `.db`/`.bak` selecionado, restaura o banco SQLite junto com todas as imagens vinculadas e cria uma cópia preventiva de segurança antes de restaurar.
- **📂 Exportação em Lote para TXT:** Exporta todas as anotações do diário para uma pasta em arquivos individuais `DD MM AAAA.txt`.
- **🔤 Outras Configurações e Dicionário Ortográfico:** Gerencie palavras personalizadas do corretor ortográfico (adicionar/remover) e acesse rapidamente opções de conta, CPF, senha, atalhos e atualizações.

### 8. ⌨️ Atalhos do Sistema, Novidades e Controle de Usuários
- **⌨ Atalhos do Sistema e Menu Lateral Inteligente:** Botão dedicado acima de **✨ Novidades** na barra lateral que abre uma janela centralizada e pesquisável listando todos os atalhos de teclado implementados no aplicativo. O estado recolhido/expandido do menu lateral é salvo automaticamente por usuário no SQLite, e a navegação entre todas as telas utiliza cache inteligente com preservação de estado (inclusive textos não salvos) para transições instantâneas.
- **✨ Novidades Offline:** Botão dedicado na barra lateral para consultar o histórico completo de novidades e melhorias de cada versão diretamente no aplicativo, sem necessidade de internet.
- **Gerenciamento de Usuários (Admin), Login Memorizado e Recuperação de Senha por CPF:** Cadastro de usuários com **CPF obrigatório apenas para Administradores** (opcional para usuários comuns, com máscara `000.000.000-00` e validação dos dígitos verificadores), ativação/desativação de contas, redefinição de senhas (criptografia **Argon2id**), fluxo **Esqueci minha senha** na tela de login validando o CPF cadastrado (armazenamento seguro por hash, proteção anti-enumeração e bloqueio progressivo contra tentativas repetidas), opção **Salvar usuário e senha** com proteção nativa **Windows DPAPI** e troca rápida de usuário sem sair da sessão.

---

## 📖 Como Usar o Sistema

### Opção 1: Instalando em Qualquer Computador Windows (Sem precisar de Python)
1. Gere o pacote instalador (veja a seção *Como Gerar o Pacote Instalador* abaixo) ou localize o arquivo `dist/DiarioAnotacoes_Setup.exe`.
2. Copie o arquivo **`DiarioAnotacoes_Setup.exe`** para a máquina desejada e dê dois cliques.
3. No **Assistente de Instalação**:
   - Confirme ou escolha a pasta de instalação (padrão: `%LOCALAPPDATA%\Programs\DiarioAnotacoes`).
   - Marque as opções para criar atalhos na **Área de Trabalho** e no **Menu Iniciar**.
   - Clique em **🚀 Instalar Agora**.
4. Ao abrir o aplicativo pela primeira vez, cadastre o **Administrador Inicial** informando nome completo, usuário, CPF e senha.

### Opção 2: Executando a partir do Código-Fonte (Python)

#### 1. Pré-requisitos
- **Windows 10 ou Windows 11**
- **Python 3.10+** instalado

#### 2. Instalar Dependências
No terminal (PowerShell ou CMD) na pasta do projeto:
```bash
pip install -r requirements.txt
```

#### 3. Iniciar a Aplicação
```bash
python main.py
```

---

## 📦 Como Gerar o Pacote Instalador do Windows (`.exe`)

Para compilar tanto o **Pacote Instalador do Windows** quanto o **Executável Portátil**, execute:

```bash
python build_exe.py
```

Ao final do processo, serão gerados na pasta `dist/`:
- **`dist/DiarioAnotacoes_Setup.exe`** (e `dist/Instalador_DiarioAnotacoes_Setup.exe`): Instalador gráfico completo para instalar o sistema em outra máquina Windows.
- **`dist/DiarioAnotacoes.exe`**: Versão portátil standalone de arquivo único.

---

## 🧪 Executando os Testes Automatizados

Para rodar toda a suíte de testes unitários e de integração:

```bash
python -m unittest discover -s tests
```

---

## 🏷️ Controle de Versão

Este projeto segue o padrão **Semantic Versioning (`MAJOR.MINOR.PATCH`)** e **Conventional Commits**:

- **`VERSION`**: Armazena a versão atual do aplicativo como fonte única de verdade.
- **`CHANGELOG.md`**: Mantém o histórico completo das versões por data e categoria (`Added`, `Changed`, `Fixed`, `Removed`, `Security`).
- **`version.py`**: Lê dinamicamente o arquivo `VERSION` para exibição na interface e verificação de atualizações via GitHub Releases.

---

## 📂 Estrutura de Diretórios

```text
DAILYNotes/
├── VERSION                         # Versão atual do aplicativo (SemVer)
├── CHANGELOG.md                    # Histórico completo de versões e alterações
├── version.py                      # Leitor centralizado de versão e URLs do GitHub
├── main.py                         # Ponto de entrada principal da aplicação
├── config.py                       # Configurações gerais, caminhos e paleta de temas
├── build_exe.py                    # Gerador automatizado do executável e do instalador Windows
├── installer_wizard.py             # Assistente gráfico de instalação (Setup Wizard) para Windows
├── diario_anotacoes.spec           # Especificação PyInstaller (executável portátil)
├── diario_anotacoes_onedir.spec    # Especificação PyInstaller (pacote base do instalador)
├── instalador_setup.spec           # Especificação PyInstaller (instalador Setup.exe)
├── assets_gen.py                   # Utilitário de preparação de ícones (.ico e .png)
├── assets/                         # Ícones oficiais da aplicação
├── database/                       # Conexão SQLite, schema DDL, FTS5 e migrações
├── models/                         # Modelos de domínio (User, DiaryEntry, Note, NoteFolder)
├── services/                       # Regras de negócio (Auth, Diário, Notas, Busca, Importação, Backup, Ortografia)
├── views/                          # Telas CustomTkinter e componentes visuais (Calendário, Diálogos, Leitor)
├── utils/                          # Utilitários de datas, textos/acentos e validações
└── tests/                          # Testes automatizados unitários e de integração
```
