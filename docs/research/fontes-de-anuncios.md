# Fontes de anúncios: viabilidade de Facebook Marketplace e OLX Brasil

Data da consulta: 2026-11-27
Escopo: app pessoal, local, Windows, uso individual, não comercial, sem redistribuição de dados.
Método: apenas leitura de páginas públicas de termos, documentação e notícias (WebSearch/WebFetch). Nenhum scraping, nenhum acesso autenticado, nenhuma tentativa de contornar bloqueio.

Aviso: isto é um levantamento técnico, não parecer jurídico. Os termos mudam; reconfirme antes de implementar.

## 1. Resumo executivo

| Integração | Classificação | Motivo curto |
|---|---|---|
| Facebook Marketplace, automação/scraping (mesmo logado, mesmo pessoal) | **Indisponível** | Termos proíbem coleta automatizada sem permissão escrita; sem API pública de leitura |
| Facebook Marketplace, API oficial | **Indisponível** para este caso | Marketplace Partnership é só para publicar (Item/Seller API) por parceiros qualificados; Content Library é para pesquisa com acesso controlado |
| Facebook Marketplace, link de busca aberto no navegador do usuário | **Viável** | Nenhuma coleta; o app só guarda e abre URLs |
| Facebook Marketplace, importação manual (colar URL/texto) | **Limitada** (viável) | Depende de ação do usuário por anúncio; sem leitura automática da página |
| OLX Brasil, scraping/robô/crawler | **Indisponível** | Termos do Grupo OLX proíbem robôs/scripts/spiders e web crawling (trecho reportado, ver 3.2); robots.txt/páginas retornam 403 a clientes automatizados |
| OLX Brasil, API oficial | **Indisponível** | Portal de desenvolvedores só cobre mercados europeus; parcerias não aceitam hobbistas |
| OLX Brasil, link de busca aberto no navegador | **Viável** | Mesmo princípio |
| OLX Brasil, importação manual | **Limitada** (viável) | Idem Marketplace |
| Alertas nativos (e-mail/push) das plataformas | **Limitada** | Existem no app/site da plataforma, mas só no canal dela; não há RSS; não confirmei e-mail de alerta para OLX Brasil nem para Marketplace |
| Extensão de navegador acionada pelo usuário (clique por página aberta) | **Limitada, risco médio** | Zona cinzenta: lê a página que o próprio usuário abriu, sem varrer; ainda pode conflitar com termos |

## 2. Facebook Marketplace

### 2.1 Termos e política de automação

- Termos de Serviço do Facebook (https://www.facebook.com/terms), seção 3.2: "Você não pode acessar ou coletar dados dos nossos Produtos usando meios automatizados (sem nossa permissão prévia)" e "ou tentar acessar dados que não tenha permissão para acessar". Também proíbe "fazer, ou tentar fazer, nada para burlar, contornar ou substituir quaisquer medidas tecnológicas". A página não usa a palavra "scraping", mas "meios automatizados" cobre isso.
- Termos de Coleta Automatizada de Dados da Meta (https://www.facebook.com/apps/site_scraping_tos_terms.php), seção 2: "You will not engage in Automated Data Collection without first obtaining Meta's express written permission". Aceitar os termos não equivale à permissão; ela é concedida em processo formal separado. Quem coleta deve respeitar robots.txt, usar identificadores próprios e a Meta pode auditar e suspender.
- robots.txt (https://www.facebook.com/robots.txt): cabeçalho diz "Collection of data on Facebook through automated means is prohibited unless you have express written permission". O grupo `User-agent: *` tem `Disallow: /`, e crawlers de IA nomeados (GPTBot, ClaudeBot etc.) também. Não há regra específica para `/marketplace`; vale a regra geral.
- Conclusão: o fato de o uso ser pessoal não cria exceção nos termos citados. Automação de navegador logada seria acesso automatizado a dados de conta, o que a seção 3.2 proíbe, e arrisca suspensão da conta pessoal do usuário (risco alto: perde-se conta, Marketplace e eventualmente outras funções ligadas).

### 2.2 API oficial

- Marketplace Partnerships (https://developers.facebook.com/docs/marketplace/partnerships/): programa para "parceiros terceiros qualificados" distribuírem classificados no Marketplace. Há Item API e Seller API para carregar, atualizar e excluir itens e vendedores. A página não descreve leitura de anúncios. É caminho de publicação, não de consulta, e não é aberto a pessoa física.
- Meta Content Library e API (https://developers.facebook.com/docs/content-library-and-api/content-library-api/guides/fb-marketplace e https://developers.facebook.com/docs/content-library-and-api/): possui guia de dados de Marketplace (anúncios públicos pesquisáveis por palavra-chave em título e descrição, filtros por país, categoria, preço, data). Porém a página diz que "a Biblioteca de Conteúdo e a API são ambientes de acesso controlado", com aprovação via ICPSR/CASD e contrato de termos de pesquisa. Destina-se a pesquisadores qualificados, não a uso pessoal de compra. Não confirmei os critérios finais de elegibilidade (página "Get Access" não foi lida), mas o desenho aponta para pesquisa institucional.
- Não encontrei Graph API pública para ler anúncios de Marketplace de terceiros. Fontes secundárias de blog afirmam o mesmo (baixa confiança, não oficial).
- Novo: o app "Achados" (https://about.fb.com/br/news/2026/11/chegou-o-achados-o-melhor-lugar-para-garimpar-tudo-o-que-voce-ama/, 17/11/2026) agrega itens de Marketplace, Grupos e Instagram, só Android, Brasil. O texto não menciona API, busca salva nem alertas. Útil como canal de uso manual do usuário; não é fonte integrável.

### 2.3 Dados por caminho

| Caminho | Dados | Observação |
|---|---|---|
| Scraping/automação | Título, preço, local, fotos, vendedor | Proibido; não usar |
| Partner Item/Seller API | Escrita de itens próprios | Não serve para ler anúncios alheios |
| Content Library API | Título, descrição, preço, país, categoria, mídia (com limites) | Acesso controlado a pesquisa |
| Busca salva/alerta nativo do Facebook | Notificação no app/conta do usuário | Fica no ecossistema Meta; não confirmei fluxo oficial atual (fontes lidas foram blogs, p.ex. https://tecnoblog.net/370010/o-que-e-facebook-marketplace/) |

## 3. OLX Brasil

### 3.1 API oficial

- Portal de desenvolvedores do Grupo OLX (https://developer.olxgroup.com/faq): "OLX owns a few marketplaces worldwide, but not all have integrations through API or available integrations at all. We support only the ones described in the Marketplaces section for European Market." Acesso é para "OLX Partners" que integram um sistema de gestão de estoque (CRM) com as APIs; "Students, someone that wants to try out, ... will not be approved during registration process." Brasil não é citado.
- A API pública conhecida (https://developer.olx.pt) é de Portugal e para anunciantes (publicar e gerir anúncios), não para varrer anúncios de terceiros.
- Integrações no Brasil existem via parceiros comerciais (p.ex. Base.com https://base.com/pt-BR/integracoes/olx/ para publicar/sincronizar estoque; fornecedores automotivos alegam API OAuth2), mas são para anunciantes profissionais. Sem documentação pública de leitura/busca para pessoas físicas.
- Novidade: em 28/05/2026 o Grupo OLX integrou seu inventário de carros e bens de consumo ao ChatGPT (https://www.baguete.com.br/noticias/itens-da-olx-agora-podem-ser-buscados-no-chatgpt). A matéria não detalha mecanismo técnico nem acesso para terceiros. Indica que a OLX distribui dados por parceria fechada, não por API aberta. Para o usuário final, serve como busca manual (perguntar ao ChatGPT), sem integração programática.

### 3.2 Termos e automação

- A página principal dos termos (https://www.olx.com.br/termos-e-condicoes-gerais-de-uso) e o robots.txt (https://www.olx.com.br/robots.txt) retornaram HTTP 403 ao cliente automatizado desta pesquisa. Não tentei contornar. O bloqueio já é um indício de política anti-automação.
- Termos do Grupo OLX (versão publicada em https://grupoolx.com.br/termos-e-condicoes, atualização informada: 11/12/2024; PDF em https://ajuda.olx.com.br/public/Termos_e_Condicoes_de_Uso_OLX_27022025_727855f932.pdf, título "Grupo OLX. Termos e Condições de Uso. 20092024"). Não consegui extrair o texto do PDF (ferramenta retornou binário). Por resultados de busca, a cláusula de conduta diz, em essência: "Você não usará e não autorizará terceiros a utilizar quaisquer meios automatizados incluindo, sem limitação, robôs, scripts ou spiders" (trecho reportado a partir de termos de marcas do Grupo OLX, como Datazap/Zap, em https://www.datazap.com.br/termos-de-uso/; não verificado literalmente no PDF da OLX Brasil). A lista de "Produtos e Serviços Proibidos" do Grupo OLX (https://ajuda.olx.com.br/public/Grupo_OLX_Termos_e_Condicoes_de_Uso_MAI_24_c212451222.pdf) é reportada como incluindo "Realizar web crawling no Site, reproduzir, exibir, copiar, transformar, modificar, desmontar, realizar engenharia reversa" (idem: não verificado literalmente, o PDF excedeu o limite de download). **Ação recomendada**: abrir manualmente esses PDFs e conferir os trechos antes de qualquer decisão.
- Existem muitos scrapers comerciais de OLX Brasil (Apify etc.), o que mostra que a prática existe, não que seja permitida.

### 3.3 Dados por caminho

| Caminho | Dados | Observação |
|---|---|---|
| Scraping | Título, preço, local, fotos, vendedor | Proibido pelos termos reportados; não usar |
| API de parceiro | Gestão de anúncios próprios | Não aberta a pessoas físicas, só mercados europeus no portal |
| Busca salva/alerta nativo da OLX | Notificação no app/conta | Não confirmei fluxo oficial (ajuda.olx.com.br não retornou artigo sobre busca salva; o app lista notificações e busca avançada, https://apps.apple.com/BR/app/id692808319) |

## 4. Alternativas legítimas (sem scraping)

1. Busca salva como link aberto pelo navegador do usuário. O app guarda uma lista de URLs de busca (OLX e Facebook Marketplace) com rótulo, filtros e preço máximo anotado, e abre no navegador padrão com um clique (`Start-Process`/`shell open`). Zero coleta; o usuário vê a página logado como quiser. Custo: baixo. Risco: nenhum. Limite: o app não sabe o que há de novo.
2. Importação manual. O usuário cola URL e/ou texto/preço do anúncio num formulário; o app guarda título, preço, URL, data, nota e status. Custo: baixo (formulário + armazenamento local). Risco: nenhum, desde que não busque a URL automaticamente (não fazer fetch da página colada). Limite: esforço manual.
3. Alertas nativos das plataformas. Ativar notificação/busca salva dentro do app oficial; o usuário recebe push/e-mail no canal da plataforma. O app local só serve de painel: o usuário cola o link do alerta recebido (item 2). Não há RSS oficial em nenhuma das duas, até onde pesquisei. Custo: baixo. Risco: nenhum para o app.
4. Extensão de navegador acionada pelo usuário. O usuário abre o anúncio, clica no botão da extensão e ela captura título, preço e URL da página já aberta e envia ao app local. Não faz varredura nem login automático. Custo: médio (manifest, mensageria local). Risco: médio. É leitura do DOM de página em uso humano, mas os termos do Facebook falam em "meios automatizados" sem excluir ferramentas de uso pessoal; no OLX, "scripts" aparecem na lista proibida. Tratar como zona cinzenta; preferir a importação manual (copiar e colar) como padrão e deixar a extensão como opcional para o usuário aceitar o risco, sem rodar em segundo plano nem em múltiplas páginas.
5. Fontes oficiais alternativas. Sites com API/RSS pública (ex.: Mercado Livre API oficial, Enjoei, buscadores de ofertas com RSS) podem complementar. Não pesquisados aqui; avaliar em outra rodada.

## 5. Matriz final

| Plataforma | Caminho | Classificação | Dados obtidos | Custo | Risco | Fonte |
|---|---|---|---|---|---|---|
| Facebook Marketplace | Scraping / automação de navegador | Indisponível | n/a | n/a | Alto (suspensão de conta, violação de termos) | https://www.facebook.com/terms ; https://www.facebook.com/apps/site_scraping_tos_terms.php |
| Facebook Marketplace | API de parceiros (Item/Seller) | Indisponível (só escrita, parceiro qualificado) | n/a | n/a | n/a | https://developers.facebook.com/docs/marketplace/partnerships/ |
| Facebook Marketplace | Content Library API | Indisponível (pesquisa, acesso controlado) | Anúncios públicos | Processo institucional | n/a | https://developers.facebook.com/docs/content-library-and-api/ |
| Facebook Marketplace | Link de busca no navegador | Viável | Nenhum automático | Baixo | Nenhum | n/a |
| Facebook Marketplace | Importação manual | Limitada | O que o usuário digitar | Baixo | Nenhum | n/a |
| Facebook Marketplace | Alerta nativo | Limitada | Notificações no app Meta | Baixo | Nenhum | https://tecnoblog.net/370010/o-que-e-facebook-marketplace/ (secundária) |
| OLX Brasil | Scraping / robô | Indisponível | n/a | n/a | Alto (bloqueio, violação) | https://grupoolx.com.br/termos-e-condicoes |
| OLX Brasil | API oficial | Indisponível (só Europa/parceiros) | n/a | n/a | n/a | https://developer.olxgroup.com/faq |
| OLX Brasil | Link de busca no navegador | Viável | Nenhum automático | Baixo | Nenhum | n/a |
| OLX Brasil | Importação manual | Limitada | O que o usuário digitar | Baixo | Nenhum | n/a |
| OLX Brasil | Alerta nativo | Limitada (não confirmado) | Notificações no app OLX | Baixo | Nenhum | https://apps.apple.com/BR/app/id692808319 |
| Ambas | Extensão acionada pelo usuário | Limitada, zona cinzenta | Página aberta pelo usuário | Médio | Médio | termos acima |

## 6. Recomendação para o app

- Implementar primeiro: (a) cadastro de buscas salvas com botão "abrir no navegador"; (b) formulário de importação manual (URL + título + preço + notas); (c) opcional, campo para colar o texto do e-mail/notificação de alerta.
- Não implementar: scraping, headless browser, cookies/sessão de Facebook ou OLX, nem fetch automático das URLs coladas.
- Pendências de verificação (não bloqueiam o plano): ler os PDFs de termos da OLX Brasil e confirmar os trechos citados em 3.2; confirmar nas Centrais de Ajuda oficiais como funcionam busca salva e alertas (Facebook e OLX); confirmar critérios de acesso da Meta Content Library (página "Get Access").

## 7. Limitações desta pesquisa

- olx.com.br (termos, robots.txt, ajuda) retornou 403 ao cliente automatizado; não foi contornado.
- PDFs de termos da OLX vieram como binário; os trechos de cláusula da OLX vêm de resultados de busca e estão marcados como não verificados literalmente.
- Informações sobre alertas nativos vêm de blogs, não da central de ajuda oficial.

## 8. URLs consultadas

- https://www.facebook.com/terms
- https://www.facebook.com/robots.txt
- https://www.facebook.com/apps/site_scraping_tos_terms.php
- https://developers.facebook.com/docs/marketplace/partnerships/
- https://developers.facebook.com/docs/content-library-and-api/
- https://developers.facebook.com/docs/content-library-and-api/content-library-api/guides/fb-marketplace
- https://about.fb.com/br/news/2026/11/chegou-o-achados-o-melhor-lugar-para-garimpar-tudo-o-que-voce-ama/
- https://developer.olxgroup.com/faq
- https://grupoolx.com.br/termos-e-condicoes
- https://ajuda.olx.com.br/public/Termos_e_Condicoes_de_Uso_OLX_27022025_727855f932.pdf
- https://ajuda.olx.com.br/public/Grupo_OLX_Termos_e_Condicoes_de_Uso_MAI_24_c212451222.pdf
- https://www.datazap.com.br/termos-de-uso/
- https://www.baguete.com.br/noticias/itens-da-olx-agora-podem-ser-buscados-no-chatgpt
- https://base.com/pt-BR/integracoes/olx/
- https://tecnoblog.net/370010/o-que-e-facebook-marketplace/
- https://apps.apple.com/BR/app/id692808319
