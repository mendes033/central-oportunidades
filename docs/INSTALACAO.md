# Instalação (Windows)

> **Validação.** Foram executados 39 testes Pester, instalação e atualização em pastas isoladas e início do pacote por tarefa agendada de teste. O logon real e o rollback por falha não foram exercitados.

## Pré-requisitos

| Item | Requisito | O instalador verifica? |
|---|---|---|
| Sistema | Windows 10 ou 11, 64 bits (x64). ARM64 roda por emulação x64 (não testado) | sim |
| PowerShell | Windows PowerShell 5.1 (já vem no Windows 10/11) ou PowerShell 7 | sim |
| Espaço em disco | pelo menos 600 MB livres na unidade de `%LOCALAPPDATA%` | sim |
| Porta | `127.0.0.1:47831` livre (ou use `-Port`) | sim |
| Rede | HTTPS para `github.com` / `api.github.com` (somente na instalação/atualização) | falha com mensagem se não houver |
| Administrador | **não é necessário**; tudo é por usuário | — |
| .NET | **não é necessário**: o app é self-contained | — |
| Navegador | qualquer navegador moderno, para abrir `http://127.0.0.1:47831/` | — |
| IA (opcional) | CLI Codex ou Claude Code já instalada e autenticada por você, **ou** chave de API OpenAI/Anthropic | o app informa disponibilidade em `GET /api/ai/providers` |

Cada requisito não atendido gera uma mensagem acionável (todos os problemas são listados juntos) e código de saída 2.

## Instalação

Recomendado: **baixar, revisar e só então executar**, fixando uma tag ou commit. Não faça `iwr ... | iex`.

```powershell
iwr -useb https://raw.githubusercontent.com/mendes033/central-oportunidades/v0.1.6/install/install.ps1 -OutFile install.ps1
notepad install.ps1        # revise o script antes de executar
./install.ps1 -Repo mendes033/central-oportunidades -Version v0.1.6
```

Em uma linha (o mesmo, sem a etapa de revisão; **o `-Repo` é obrigatório**, o script não adivinha de onde veio):

```powershell
iwr -useb https://raw.githubusercontent.com/mendes033/central-oportunidades/v0.1.6/install/install.ps1 -OutFile install.ps1; ./install.ps1 -Repo mendes033/central-oportunidades -Version v0.1.6
```

Se a política de execução bloquear o script: `powershell -ExecutionPolicy Bypass -File .\install.ps1 -Repo mendes033/central-oportunidades -Version v0.1.6` (vale só para aquele processo).

Para ver o que seria feito sem alterar nada: acrescente `-WhatIf`.

### O que o instalador faz

1. Confere os pré-requisitos.
2. Resolve a release (`-Version latest` consulta `api.github.com`; prefira uma tag fixa) e baixa, por HTTPS, o asset `central-oportunidades-win-x64-<versão>.zip` e o `SHA256SUMS.txt`. Convenção: tag `v0.1.6`, asset `...-0.1.6.zip`.
3. **Verifica o SHA256 do zip contra o `SHA256SUMS.txt`**; se diferir (ou se o arquivo não estiver listado), aborta com código 3 **antes de extrair**. `-Sha256 <hash>` permite conferir também contra um hash obtido por outro canal.
4. Extrai em pasta de staging com proteção contra zip-slip (entrada que sai da pasta de destino aborta tudo) e limite de 2 GB descompactado.
5. Para o app (se estiver rodando), faz backup do banco (se existir), troca os binários e preserva os dados.
6. Registra a Tarefa Agendada `CentralOportunidades` (usuário atual, gatilho **ao fazer logon**, sem administrador, janela oculta, reinício em falha até 3 vezes com intervalo de 1 min, uma instância por vez, sem limite de duração) e cria o atalho `Central de Oportunidades` no Menu Iniciar.
7. Inicia o app e aguarda `http://127.0.0.1:47831/api/health` responder `status: ok` (até 45 s). Se for uma atualização e o health check falhar: **rollback** (binários anteriores + banco do backup) e código de saída 4.

### Onde ficam as coisas

| O quê | Onde |
|---|---|
| Binários | `%LOCALAPPDATA%\Programs\CentralOportunidades\app` |
| Registro da instalação (versão, repo, porta) | `%LOCALAPPDATA%\Programs\CentralOportunidades\install.json` |
| Dados do usuário (SQLite `central.db`) | `%LOCALAPPDATA%\CentralOportunidades\data` |
| Logs | `%LOCALAPPDATA%\CentralOportunidades\logs` |
| Backups feitos pelo instalador | `%LOCALAPPDATA%\CentralOportunidades\data\backups\<data>-pre-update\` |
| Tarefa agendada | `CentralOportunidades` (Agendador de Tarefas) |
| Atalho | Menu Iniciar, `Central de Oportunidades.url` |

O app é iniciado com `--data-dir <pasta de dados> --port <porta>` e escuta **somente** em `127.0.0.1`.

## Operação

```powershell
./install.ps1 -Action Status                  # instalado? tarefa? processo? health check? (exit 0 só se saudável)
./install.ps1 -Action Stop
./install.ps1 -Action Start
./install.ps1 -Action Update -Version v0.1.6   # backup do banco + troca + health check + rollback se falhar
./install.ps1 -Action Update -Force           # reinstala a mesma versão
./install.ps1 -Action Uninstall               # remove tarefa, atalho e binários; PRESERVA os dados (pergunta, padrão Não)
./install.ps1 -Action Uninstall -RemoveData   # remove também os dados do usuário (irreversível)
```

- `Update`/`Install` reutilizam o `-Repo` gravado em `install.json`.
- `Uninstall` **nunca apaga dados sem opção explícita**: sem `-RemoveData` ele pergunta (padrão Não); em sessão não interativa os dados são preservados. Com `-RemoveData`, ainda recusa apagar se a pasta não for exatamente a pasta de dados esperada.
- `-FromLocal <zip|pasta>` instala sem rede (testes/offline). Zip: o hash é conferido se houver `SHA256SUMS.txt` ao lado; pasta: sem verificação.
- `-NoStart` não inicia o app; `-SkipTask` não registra a tarefa (uso avançado/testes).

Códigos de saída: 0 sucesso; 1 erro geral; 2 requisitos não atendidos; 3 falha de integridade (hash/zip); 4 app não respondeu ao health check (com rollback em atualização).

## Gerar a release (mantenedor)

```powershell
./scripts/build-release.ps1 -Version 0.1.6
```

Executa `npm ci` + `npm run build` em `src/Opportunity.Web`, `dotnet publish -c Release -r win-x64 --self-contained` de `src/Opportunity.Api`, copia `dist` para `wwwroot`, gera `artifacts/release/central-oportunidades-win-x64-0.1.6.zip` e `SHA256SUMS.txt`. **Não publica nada.** O envio ao GitHub é manual (`gh release create v0.1.6 <zip> <sums> --repo mendes033/central-oportunidades`), depois de revisar os artefatos. Requer `dotnet` (SDK 8) e `npm` no PATH.

## Credenciais, custos e limitações

- **Credenciais:** chaves de API são enviadas por `PUT /api/settings/secrets` e guardadas com DPAPI do usuário Windows; nunca em logs, no repositório ou em texto claro no banco. Detalhes e limites em [SEGURANCA.md](SEGURANCA.md). CLIs (Codex/Claude Code) usam o **login que você mesmo fez** nelas; o app não lê nem copia as credenciais delas.
- **Custos potenciais** (valores da pesquisa de 2026-11-27 em [research/ia-cli-e-apis.md](research/ia-cli-e-apis.md) e [research/rotas-e-referencias.md](research/rotas-e-referencias.md); **não reverificados** aqui, confira antes de usar):
  - APIs OpenAI/Anthropic: cobrança por token; busca na web nas duas APIs ~US$ 10 por 1.000 buscas, além dos tokens. Uma análise pequena custa frações de centavo de dólar, mas o gasto cresce com perfis, anúncios e frequência. Defina frequências conservadoras.
  - CLI com login de assinatura: consome a franquia do plano, sem custo marginal, mas com limites e termos que **mudaram várias vezes** (principalmente Claude Code com assinatura em uso automatizado). CLI com chave de API: cobrança por token.
  - Pesquisa de preços: Tavily gratuito (~1.000 créditos/mês, sem cartão, segundo a pesquisa); Brave exige cartão.
  - Rotas/geocodificação: servidores públicos gratuitos (OSRM demo, Nominatim) com limite de ~1 requisição/s, sem garantia; pedágios **não** são calculados (ficam "desconhecidos", nunca zero).
  - O app exibe provedor e modelo usados e falhas; não presuma acesso a um modelo só pelo nome.
- **Fontes de anúncios:** para o Facebook, a coleta automatizada requer autorização; para a OLX, a viabilidade da coleta automática não foi confirmada. Nesta versão, use os links de busca no navegador e importe os dados do anúncio. Ver [research/fontes-de-anuncios.md](research/fontes-de-anuncios.md) e `GET /api/sources`.

## Limites da validação

- O pacote foi instalado em uma pasta isolada, iniciado por tarefa agendada de teste e desinstalado preservando dados. A atualização local também foi exercitada.
- O início por logon real, o rollback após falha de saúde, sistemas ARM64 e políticas corporativas restritivas não foram exercitados.
- As quatro integrações de IA foram verificadas por testes simulados; Codex CLI e rotas também foram testados ao vivo. O Claude CLI estava limitado por cota e as APIs não foram testadas com chaves reais.
- O binário não é assinado digitalmente; SmartScreen ou antivírus podem alertar.

## Acesso opcional pelo Wi-Fi

> **Aviso de segurança: o acesso pela rede local NÃO tem senha.** Quando ativado, **qualquer pessoa ou dispositivo conectado ao mesmo Wi-Fi/rede** que alcance o endereço do PC pode abrir a Central, **ler todos os dados** (perfis, anúncios, preços, histórico) e **alterá-los ou apagá-los**. A opção é desativada por padrão e só é ligada se você criar o `lan.json` abaixo. Ative somente em rede doméstica confiável (nunca em Wi-Fi público, de hotel, empresa, universidade ou com convidados) e desative quando não precisar. Tudo o que a interface permite fazer (inclusive alterar configurações e disparar análises com os provedores de IA configurados, que podem ter custo) fica disponível a quem estiver na rede.

O serviço normalmente aceita conexões apenas no próprio computador. Para ativar acesso na rede local, crie o arquivo `lan.json` na pasta de dados `%LOCALAPPDATA%\CentralOportunidades\data`, substituindo o endereço pelo IPv4 privado atual do PC:

```json
{
  "Lan": {
    "Enabled": true,
    "Address": "192.168.3.9",
    "Port": 47832
  }
}
```

Reinicie o serviço. Na primeira inicialização, ele gera o certificado `lan-<ip>.pfx` na mesma pasta, com acesso restrito ao usuário Windows atual, e o reutiliza nas inicializações seguintes. Abra `https://<ip-do-pc>:47832` no celular conectado à mesma rede: a Central abre direto, **sem tela de senha nem login**. O certificado é autossinado: o navegador mostrará um aviso de certificado não confiável e exige confirmação para prosseguir; confirme que o endereço é o do seu PC. O arquivo do certificado é privado. Ao iniciar, o serviço registra um aviso de que o acesso LAN sem senha está ativo.

**Arquivo `lan-password.txt` de versões anteriores:** não é mais criado, lido nem usado, e o serviço não o altera. Se existir na pasta de dados, ele é inofensivo e você pode apagá-lo manualmente; se a senha dele foi reaproveitada em outro lugar, troque-a por precaução.

**O que continua protegido (e o que não):** a porta LAN só atende HTTPS, ligada ao IP privado configurado, e recusa requisições com `Host` diferente de `https://<ip>:<porta>`, `Origin` de outro site, `Sec-Fetch-Site` diferente de `same-origin` (ou `none`, só em leitura) e escritas sem o cabeçalho `X-Central: 1`. Isso protege contra **páginas de outros sites** abertas no seu celular ou PC tentando agir na Central; **não** protege contra uma pessoa na rede, que pode simplesmente abrir o endereço (ou usar `curl`) e fazer tudo. Não há criptografia de identidade: o HTTPS só impede leitura do tráfego por terceiros. Os cabeçalhos `Origin` e `Sec-Fetch-Site` são verificados quando presentes, mas não são exigidos (navegadores os omitem em alguns casos); a exigência para escrita é `X-Central`. A porta local `127.0.0.1` continua exatamente como antes, apenas no próprio computador.

O firewall do Windows precisa permitir entrada na porta configurada, somente em redes confiáveis; a alteração pode exigir permissão administrativa. A rede e o roteador devem permitir comunicação entre os dispositivos (algumas redes de convidados os isolam). Se o endereço do PC mudar, atualize `lan.json` e reinicie. Se o endereço não estiver disponível ou a porta estiver ocupada no início, o serviço continua apenas em `127.0.0.1`; uma alteração de porta por outro processo durante a inicialização ainda pode impedir o início. Não encaminhe essa porta para a internet (sem senha, ela daria acesso total a qualquer pessoa).

**Como desativar o acesso pela rede:** edite `lan.json` e defina `"Enabled": false` (ou apague o arquivo) e reinicie o serviço; a porta LAN deixa de existir e a Central continua só em `127.0.0.1`. Para fechar também no Windows, remova a regra de firewall que liberou a porta configurada (padrão 47832) ou restrinja-a ao perfil de rede privada. O certificado `lan-<ip>.pfx` pode ser mantido (será reutilizado se reativar) ou apagado.
