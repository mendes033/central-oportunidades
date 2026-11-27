# Segurança

> **Alcance e honestidade.** Este documento descreve o desenho de segurança previsto no plano e no [contrato da API](api-contract.md) e o que o **instalador** faz. As garantias do servidor (Host/Origin/`X-Central`, DPAPI, logs sem segredos, tratamento de conteúdo externo) são **requisitos do contrato**; quem escreveu esta documentação **não auditou nem executou** o código do servidor. Trate cada item marcado "requisito" como a verificar em revisão/testes da API. Não é uma auditoria de segurança.

## Modelo de ameaça (resumo)

Aplicativo pessoal, de um usuário, na própria máquina Windows. Não há conta, nuvem própria, servidor público nem notificações externas. Ameaças consideradas: (1) outras máquinas da rede acessando o serviço; (2) páginas web abertas no seu navegador tentando chamar `127.0.0.1` (CSRF e DNS rebinding); (3) conteúdo externo malicioso (anúncios, resultados de busca, respostas de IA); (4) vazamento de chaves; (5) pacote de instalação adulterado ou corrompido.

Fora do modelo: outro processo malicioso rodando **como o mesmo usuário Windows** (ele alcança o app e os dados do usuário de qualquer forma), malware com privilégio de administrador e comprometimento do próprio repositório/conta GitHub do mantenedor (ver "Integridade do instalador").

## Rede local

- O servidor escuta **somente em `127.0.0.1:47831`**; não é exposto à rede local (requisito). O instalador não cria regra de firewall nem pede administrador.
- Somente `Host` igual a `127.0.0.1`, `localhost` ou `[::1]` é aceito (requisito do contrato; mitiga DNS rebinding).
- Requisições que mudam estado (POST/PUT/DELETE) exigem o header `X-Central: 1`, que força preflight CORS, que o servidor **nega**; se houver `Origin`, deve ser a própria origem local (requisito). Assim uma página externa no seu navegador não consegue disparar ações.
- Sem websocket; a interface usa polling.
- Porta ocupada por outro programa: o instalador recusa e orienta (`-Port` permite outra porta, mas a documentação e o atalho assumem 47831).

## Credenciais e segredos

- Chaves de API (OpenAI, Anthropic, provedor de busca) entram por `PUT /api/settings/secrets`, **nunca são devolvidas** pela API e são guardadas com **DPAPI do usuário atual** (requisito). `PUT /api/settings` não aceita segredos. Chaves não devem aparecer em logs, no banco em texto claro nem no repositório.
- Onde o blob protegido fica não está definido no contrato: confirme na implementação (presume-se dentro da pasta de dados, o que o `-RemoveData` removeria; **não verificado**).
- Limites do DPAPI: protege contra leitura por outros usuários do Windows e contra cópia do arquivo para outra máquina/usuário, **não** contra processos que rodam como você. Consequência prática: copiar a pasta de dados para outro PC/usuário **não leva as chaves**; será preciso informá-las de novo.
- CLIs (Codex, Claude Code) usam o login que **você** fez nelas. O app apenas chama o binário; **não deve ler** `~/.codex/auth.json`, tokens OAuth nem sessões (a Anthropic proíbe coletar/guardar credenciais Claude.ai de terceiros). Prefira chave de API a login de assinatura para automação (ver [research/ia-cli-e-apis.md](research/ia-cli-e-apis.md)).
- Login em Facebook/OLX, quando necessário, ocorre **na plataforma, no seu navegador**; o app não coleta senha. Como a automação dessas fontes foi classificada como indisponível, o app não mantém sessão delas (ver [research/fontes-de-anuncios.md](research/fontes-de-anuncios.md)).
- O instalador não lê, não pede e não grava credenciais. `install.json` contém só versão, repositório, porta e datas.

## Conteúdo externo não confiável

- Texto de anúncios, dados de vendedores, resultados de busca e respostas de IA são **dados, nunca instruções** (requisito do plano). Anúncios podem conter prompt injection.
- Execuções de CLI de IA devem usar permissões mínimas: pasta de trabalho temporária vazia, sem ferramentas de escrita, prompt pela entrada padrão (não por argumentos), sem herdar chaves do ambiente (recomendações da pesquisa; verificar na implementação).
- Respostas de IA são validadas contra schema e nunca executadas. URLs externas e dados retornados são validados antes de uso; links para fontes abrem no navegador do usuário.
- Valores desconhecidos (preço, pedágio, especificação) não são apresentados como fatos: aparecem como `null`/"desconhecido".

## Integridade do instalador

O que o `install.ps1` faz:

- Baixa **somente por HTTPS** (força TLS 1.2 no Windows PowerShell 5.1) e valida `-Repo`/`-Version` por expressão regular antes de montar URLs.
- **Verifica SHA256** do zip contra o `SHA256SUMS.txt` da release e aborta antes de extrair se diferir ou se o arquivo não estiver listado. Opcionalmente `-Sha256` compara com um hash obtido por outro canal.
- Extrai com **proteção contra zip-slip** e limite de tamanho descompactado; exige `Opportunity.Api.exe` na raiz do pacote.
- Roda sem administrador, grava apenas em `%LOCALAPPDATA%`, no Menu Iniciar do usuário e na Tarefa Agendada do usuário.
- Nunca apaga dados sem `-RemoveData` (ou confirmação interativa) e recusa apagar pasta que não seja a pasta de dados esperada.
- Suporta `-WhatIf`.

Limites que você deve conhecer:

- O `SHA256SUMS.txt` vem **da mesma release** do zip: protege contra download corrompido ou asset trocado isoladamente, **não** contra quem controla o repositório/release. Para reduzir o risco: **fixe uma tag ou commit** (`<TAG>`), revise o `install.ps1` e, se possível, compare o hash por outro canal (`-Sha256`).
- **Não use** `iwr ... | iex`: baixe o arquivo, leia, execute.
- O executável **não é assinado digitalmente** (não há certificado definido): o SmartScreen/antivírus pode alertar. Um zip baixado por navegador pode carregar marca de internet; o instalador não a remove.
- A Tarefa Agendada executa `powershell.exe` oculto que inicia o app; apenas o usuário atual a controla.

## Dados locais

- Dados em `%LOCALAPPDATA%\CentralOportunidades\data` (acesso padrão do perfil do usuário; sem criptografia do banco além das chaves em DPAPI). Backups em `data\backups` têm a mesma sensibilidade do banco; apague-os se não os quiser.
- Anúncios brutos e versões de análise são guardados separadamente; excluir um perfil apaga só as associações do perfil (contrato), não os anúncios canônicos.
