# Central de Oportunidades

Aplicativo pessoal para Windows que organiza buscas por perfil, avalia anúncios com IA e ajuda a comparar custo de compra, possíveis melhorias e deslocamento. Os dados ficam no computador; a página é acessada em `http://127.0.0.1:47831`.

## Instalação

No PowerShell, execute:

```powershell
Invoke-WebRequest 'https://raw.githubusercontent.com/mendes033/central-oportunidades/v0.1.6/install/install.ps1' -OutFile "$env:TEMP\central-instalar.ps1"; powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:TEMP\central-instalar.ps1" -Repo 'mendes033/central-oportunidades' -Version 'v0.1.6'
```

O instalador baixa o pacote, verifica seu SHA-256, inicia o serviço local e registra uma tarefa para iniciá-lo no logon do usuário. Não exige administrador. Veja [instalação, atualização e remoção](docs/INSTALACAO.md) e [segurança](docs/SEGURANCA.md). O executável não é assinado digitalmente.

## Como usar

1. Abra a página local e configure o provedor de IA e o modelo. Para Codex ou Claude Code CLI, instale e autentique a ferramenta separadamente; para as APIs, informe sua própria chave. Custos e modelos disponíveis dependem da conta.
2. Crie um perfil para cada objetivo, descreva o que procura e defina orçamento, frequência e requisitos.
3. Ative o Tavily em **Configurações → Pesquisa na web**, informe a chave em **Credenciais** e execute o perfil. A Central pesquisa anúncios públicos indexados da OLX e do Facebook Marketplace, até oito candidatos por fonte, além de até quatro anúncios antigos por execução. A pesquisa também pode ser agendada; a importação manual continua disponível.
4. Veja o ranking e abra os detalhes para consultar custos, condições, incertezas e referências. Anúncios podem ser marcados como favoritos, descartados ou comprados por perfil.

A pesquisa de anúncios e de preços usa Tavily e exige uma chave própria configurada em **Configurações → Credenciais**. A pesquisa usa índices públicos, não pesquisa diretamente nos marketplaces: a cobertura é parcial e os resultados podem ter sido removidos ou alterados. Quando consegue ler a página individual, a Central mostra o preço e a localização encontrados como dados estimados, sujeitos a confirmação. Páginas indisponíveis podem continuar sem preço ou localização, deixando a comparação e o ranking incompletos. Itens claramente fora do tipo ou região ficam no filtro de ocultados e podem ser revisados. Sem o Tavily, a aplicação funciona com os anúncios importados, mas não pesquisa na web. Cada análise pode consumir chamadas de IA e de pesquisa; confira os limites da sua conta. As consultas de pesquisa podem conter termos e título dos anúncios; os dados da análise são enviados ao provedor de IA escolhido.

Em **Configurações**, informe a cidade de origem, o consumo e o preço do combustível para estimar o deslocamento. Os serviços públicos de geocodificação e rotas não exigem conta, mas têm limites e podem falhar. A distância de ida e o combustível para ida e volta são indicados separadamente; pedágios sem informação permanecem desconhecidos.

## Como interpretar as análises

A comparação é conservadora: exige identificação específica e condição compatível; bons anúncios podem ficar sem comparação quando faltarem dados. Melhorias só recebem preço quando há referências suficientes, e o preço máximo é uma estimativa condicionada ao orçamento e às informações disponíveis. Abra as fontes, confira compatibilidade, estado e disponibilidade e considere despesas não incluídas antes de comprar.

## Desenvolvimento e validação

O serviço usa ASP.NET Core e SQLite; a interface usa React e TypeScript. Rode `dotnet test Opportunity.sln`, `npm ci`, `npm test` e `npm run build` em `src/Opportunity.Web`. Os testes ao vivo exigem `OPPORTUNITY_LIVE=1` e, para CLIs, contas autenticadas. A release 0.1.0 foi verificada com 136 testes .NET, 39 testes do instalador, build e teste frontend, instalação isolada e início por tarefa agendada. Codex CLI e serviços de rota foram testados ao vivo; Claude CLI estava limitado por cota e as APIs com chaves reais não foram exercitadas.

O código é oferecido para uso pessoal e ainda pode apresentar limitações. Dados e credenciais do usuário não são compartilhados entre instalações. Informações adicionais sobre as fontes e decisões estão em [docs/research](docs/research).
