# Busca indexada (OLX e Facebook Marketplace)

Como a Central procura anúncios com o Tavily que você configurou, o que ela garante e o que não garante.

## Fluxo por execução (por perfil e por fonte)

1. **Pesquisa** (Tavily Search, restrita ao domínio da fonte): só aceita URLs de anúncios individuais (OLX `…-<id>`, Facebook `/marketplace/item/<id>`), remove duplicatas (mesmo ID) e limita a 8 candidatos.
2. **Leitura da página** (Tavily Extract com `extract_depth: "advanced"`, uma chamada por URL exata): título, preço, cidade e descrição só são aceitos se vierem da página **do próprio anúncio**. O trecho de busca nunca é usado como dado: ele pode citar ofertas de outros produtos. A leitura `basic` falhou em teste real da OLX, por isso a Central usa `advanced`.
3. **Releitura de anúncios antigos sem dados** (backfill): anúncios indexados já salvos que ainda não têm dados da página e **não apareceram na busca desta execução** (o topo da busca muda) são lidos pela URL individual salva, até 4 por execução e fonte (ver "Custo"). Só viram versão nova com mais dados (a análise anterior fica desatualizada e é refeita); importações manuais, estado (favorito/comprado/descartado), ocultação e "visto pela última vez" não mudam. Anúncios cujo título já indica outro tipo de item, descartados ou ocultados não gastam leitura.
4. **Classificação**: tipo de item e região (abaixo). Resultado novo claramente irrelevante não é importado; resultado já salvo é ocultado da lista principal, nunca apagado.
5. **Análise** (IA, deslocamento, ranking) só para o que continua visível.

Nada acessa login, sessão ou contorna bloqueio. Página bloqueada, removida, vazia, que exige login ou que só mostra recomendações é tratada como **indisponível**: preço e local ficam desconhecidos.

## Custo e cobertura

- Por execução e fonte: **1 pesquisa + até 8 extrações da busca + até 4 extrações de releitura (backfill)** = no máximo 12 extrações Tavily (créditos do seu plano). A mensagem de status da fonte informa quantas extrações foram usadas, separando as da releitura.
- **`advanced` custa mais que `basic`, em créditos e em tempo.** Pela documentação do Tavily, a extração avançada consome cerca de o dobro de créditos da básica (referência: 2 créditos por 5 URLs lidas, contra 1) e cada página demora mais para responder. Como a Central faz **uma chamada por URL**, trate o pior caso como até **2 créditos por chamada**: no teto, até 24 créditos por execução e fonte (contra até 12 com `basic`). Confira os valores e o seu consumo no painel do Tavily; eles não foram medidos aqui (nenhum serviço real foi chamado). O tempo limite das requisições de pesquisa subiu de 25 s para 60 s por causa disso; uma execução com muitas leituras pode levar alguns minutos, e cancelar interrompe antes da próxima extração.
- Anúncio já lido há menos de 24 h não é extraído de novo; anúncio importado manualmente nunca é extraído.
- **Backoff para indisponíveis**: página indisponível (removida, bloqueada, sem dados) ou que voltou sem o preço que já existia conta como "tentativa sem dado". Esperas de 24 h, 48 h e 96 h; na 4ª tentativa seguida sem dado a Central **para de consultar o anúncio automaticamente**. Uma leitura bem-sucedida zera a contagem. Erros de rede, limite e chave (HTTP 401/429/432/433, 5xx) **não** contam: não são culpa do anúncio.
- Limite, chave inválida (HTTP 401/429/432/433) ou três falhas seguidas interrompem as leituras seguintes da execução; os candidatos continuam salvos sem dados da página.
- Cancelar a execução interrompe antes de gastar a próxima extração.
- A cobertura é parcial: só entra o que o Tavily indexou e conseguiu ler. Muitas páginas do Facebook exigem login e ficam indisponíveis.

Status por fonte: `ok` (tudo lido), `partial` (parte das páginas indisponível ou leitura interrompida), `error`, `unavailable`, `skipped`. A mensagem lista: encontrados, úteis, ignorados por tipo/região, sem preço conhecido, leituras ok/falhas/já lidas e extrações usadas.

## Regras de extração (conservadoras: na dúvida, desconhecido)

- Tudo depois de blocos de recomendações ("Anúncios recomendados", "Itens similares"…) é descartado.
- **OLX**: o preço principal só é aceito pela **estrutura** do anúncio observada na OLX: título, descrição, **localização** e, depois dela, uma **linha só com o valor** (`R$ 3.150`), seguida do valor no Pix (`R$ 3.055` / `no Pix`) e das parcelas. A primeira linha com `R$` depois da localização precisa ser essa linha isolada; texto ao redor (troca por console, Pix, parcelas `12x`, cupom, desconto, "de R$ X por R$ Y", recomendações na mesma linha) → preço **desconhecido**. Valores antes da localização (a descrição, onde costuma haver "aceito troca por PS5 R$ 3.999") nunca são lidos. Sem seção de localização, sem vínculo estrutural → desconhecido.
- **Facebook**: só o campo estruturado `Price`/`Preço` (`Price R$2,300`, com vírgula de milhar = 2300, na mesma linha ou na próxima linha) ou um valor isolado logo abaixo do título do próprio anúncio. Não há mais leitura de "qualquer linha com R$". `R$2.300` e `R$2,30` são ambíguos → desconhecido; valor com texto ao redor (troca) → desconhecido.
- A URL devolvida pelo Extract precisa ser do mesmo anúncio (mesmo ID); senão a página é descartada.

## Origem e incerteza

- Resultados indexados começam a descrição com `[Resultado indexado: …]`; importações manuais nunca têm esse marcador (texto colado que começa assim é neutralizado).
- A interface mostra "preço encontrado, confirme no anúncio"; o custo do anúncio no ranking é **estimado**, a confiança nunca é alta e a análise registra a incerteza.
- Dados indexados anteriores são melhorados com segurança: leitura nova com dados substitui a incompleta (e invalida a análise anterior); leitura que falhou nunca apaga dado já lido; importação manual, favoritos, comprados e descartados nunca são alterados.
- **Leitura nova sem o preço que já existia**: a Central mantém a versão anterior **inteira** (título, preço, local e descrição) em vez de copiar o preço antigo para uma versão nova, que pareceria lida agora. A data da última leitura não muda e a tentativa conta no backoff acima.
- **Análise de versão anterior**: quando os dados do anúncio mudam depois de uma análise (também por leitura feita em outro perfil que compartilha o anúncio), essa análise não aparece como nota atual nem mantém posição no ranking (nem desloca as demais): a lista mostra "Análise desatualizada" até a reanálise (que a próxima execução faz). O histórico de análises continua disponível.

## Tipo de item e região

- **Tipo**: o perfil define a(s) família(s) desejada(s) a partir do nome e das palavras-chave (computador, console, monitor, TV, celular, tablet, periférico, veículo, móvel/eletrodoméstico, câmera, áudio). O anúncio só é rejeitado se o **título** cita explicitamente outra família e nenhuma a desejada. PC que cita PS5 em troca, PC com monitor, computador sem placa de vídeo ou que precisa de upgrade **não** são excluídos; título vago, perfil de tipo desconhecido ou componentes do tipo procurado → incerto. Preço, condição e requisitos técnicos nunca excluem (não há filtro de preço mínimo).
- **Região**: com origem e raio no perfil, a distância vem da geocodificação do local do anúncio e/ou do estado (cidade/UF do texto ou subdomínio da OLX, como `ac.olx.com.br`, comparado à caixa do estado). Só é excluído se estiver a mais de 1,5x o raio (e pelo menos 100 km além dele). Local desconhecido ou só o estado nunca é tratado como local nem confirmado; a distância mínima até a caixa do estado é só um limite inferior e **nunca** prova que o anúncio está dentro do raio. Se a geocodificação e o estado se **contradizem** (o local geocodificado fica mais perto do que o estado permite, por exemplo cidade homônima), o resultado é **incerto** e continua visível, nunca oculto.
- Resultados já salvos são reavaliados a cada execução (limite de 40 geocodificações). Só anúncios indexados no estado "novo" podem ser ocultados; o filtro **Ocultados (irrelevantes)** mostra o motivo. Favoritar, comprar ou descartar um oculto mantém a sua decisão.

## Limitações conhecidas

- A estrutura real das páginas da OLX e do Facebook pode diferir das fixtures sintéticas dos testes; o leitor trata o que não reconhece como desconhecido, então o efeito é menos dados, não dados errados. Nenhum serviço real foi chamado nos testes.
- A classificação por tipo usa o título e uma lista fixa de famílias; não usa IA. Tipos fora da lista não são rejeitados.
- As caixas dos estados são aproximadas (arredondadas para fora) e só servem para exclusões objetivas muito fora do raio.
