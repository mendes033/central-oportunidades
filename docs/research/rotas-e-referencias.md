# Rotas, geocodificação, pedágios e preços de referência — alternativas sem chave do Google

Data da pesquisa: **2026-11-27**. Contexto: app pessoal, local, Windows. Uso individual e não comercial.

Legenda: **VIÁVEL** (usar), **LIMITADA** (usar com ressalvas ou cota/cadastro), **INDISPONÍVEL** (não usar/não depender).

Limitações desta pesquisa (honestidade sobre o que foi ou não verificado):
- O Bash foi negado no ambiente, então **nenhuma requisição ao vivo** foi feita. Todos os exemplos abaixo vêm da documentação oficial (indicados), não de capturas reais. Quando um detalhe vem de memória/padrão conhecido e não foi relido na doc, está marcado como **[não reverificado]**.
- Várias fontes secundárias (blogs de fornecedores, fóruns) conflitam entre si; onde isso ocorre, está dito.
- Reverifique cotas e termos antes de implementar: eles mudam sem aviso (todas as políticas citadas dizem isso).

## Resumo executivo

| Necessidade | Escolha recomendada | Classificação |
|---|---|---|
| Rota/distância/tempo de carro | OSRM demo (`router.project-osrm.org`), com cache e 1 req/s | LIMITADA (demo, sem garantias, "não comercial razoável") |
| Rota de reserva com chave gratuita | OpenRouteService (`api.heigit.org`), 2000 dir./dia, 40/min | VIÁVEL (exige cadastro) |
| Rota alternativa sem cadastro | Valhalla público FOSSGIS | LIMITADA (política de uso justo, limites não publicados na doc) |
| GraphHopper | Free 500 créditos/dia, só não comercial, máx. 5 locais | LIMITADA |
| Geocodificação | Nominatim (1 req/s, cache, UA identificável, sem autocomplete) | VIÁVEL com disciplina |
| Geocodificação alternativa | Photon (komoot) | LIMITADA (uso razoável, sem garantia) |
| Open-Meteo geocoding | Só cidades/CEP (GeoNames), não endereços de rua | LIMITADA (inadequado para endereços) |
| Custo de pedágio no Brasil | Nenhum serviço gratuito encontrado | INDISPONÍVEL → manter "desconhecido" |
| Busca de preços por link | Tavily free (1000 créditos/mês, sem cartão) | VIÁVEL |
| Brave Search API | $5 de crédito mensal, exige cartão | LIMITADA |
| SerpApi | 250 buscas/mês grátis | LIMITADA |
| Google Custom Search JSON | Fechada a novos clientes; encerra 2027-01-01 | INDISPONÍVEL |
| Bing Search API | Aposentada em 2025-08-11 | INDISPONÍVEL |
| DuckDuckGo | Sem API oficial de busca (só Instant Answer) | INDISPONÍVEL |
| Mercado Livre `/sites/MLB/search` | Relatos de 403 mesmo com token válido (2026) | INDISPONÍVEL (na prática) |
| Distância sem rede (haversine × tortuosidade) | Fórmula local, rotulada como aproximação | VIÁVEL |

---

## 1. Rotas sem chave do Google

### 1.1 OSRM demo server — LIMITADA

- Fontes: <https://github.com/Project-OSRM/osrm-backend/wiki/Demo-server>, <https://github.com/Project-OSRM/osrm-backend/wiki/API-Usage-Policy>, <https://project-osrm.org/docs/v5.24.0/api/>
- Política (wiki Demo server): **máximo 1 requisição/segundo**; uso "razoável e não comercial"; **sem garantia** de disponibilidade, latência ou atualização de dados. Patrocinado por FOSSGIS; hosts `router.project-osrm.org` e `routing.openstreetmap.de`.
- Política (API Usage Policy, observada como referente ao servidor anterior, com remissão aos termos FOSSGIS em alemão para o atual): User-Agent válido e identificável (não imitar outro app); proibido vender acesso ou colocar atrás de paywall; acesso pode ser retirado a qualquer momento; best effort.
- Licença: dados de mapa **ODbL** (atribuição "© OpenStreetMap contributors" obrigatória); a política pede também creditar o OSRM como fonte da rota. A wiki do demo server não declara licença do servidor em si.
- Perfis: a wiki diz que o servidor roda perfis mundiais car, foot e bike. Em `router.project-osrm.org` o segmento de perfil na URL costuma servir só carro **[não reverificado]**; para escolher perfil explicitamente, o host `routing.openstreetmap.de` usa caminhos tipo `/routed-car/...` **[não reverificado]**.
- Sem cadastro, sem chave.

Requisição (formato da doc; **longitude primeiro**):

```
GET https://router.project-osrm.org/route/v1/driving/-46.6333,-23.5505;-43.1729,-22.9068?overview=false
```

(a doc usa o exemplo `http://router.project-osrm.org/route/v1/driving/13.388860,52.517037;13.397634,52.529407;13.428555,52.523219?overview=false`; as coordenadas acima, SP→RJ, são adaptação minha.)

Parâmetros relevantes da doc: `alternatives=false|true|n`, `steps`, `geometries=polyline|polyline6|geojson`, `overview=full|simplified|false`, `annotations`.

Resposta (estrutura da doc; valores ilustrativos, **não** capturados ao vivo):

```json
{
  "code": "Ok",
  "routes": [
    { "distance": 90.0, "duration": 300.0, "weight": 300.0, "weight_name": "duration",
      "legs": [ { "distance": 30.0, "duration": 100.0, "steps": [] } ] }
  ],
  "waypoints": [ ... ]
}
```

Unidades: `distance` em **metros**, `duration` em **segundos**. Verificar sempre `code == "Ok"`.

Notas de implementação: cache por par (origem, destino) arredondado; rate limit local de 1 req/s; User-Agent próprio sem dados pessoais (ex.: `central-oportunidades-local/0.1`); tratar falha com fallback haversine (seção 5).

### 1.2 OpenRouteService (ORS) — VIÁVEL (com cadastro)

- Fontes: <https://openrouteservice.org/?p=176> (plano; redireciona para heigit.org), <https://giscience.github.io/openrouteservice/hosted-api-restrictions>, <https://ask.openrouteservice.org/t/reducing-the-quota-of-deprecated-api-api-openrouteservice-org/8013>, <https://giscience.github.io/openrouteservice/api-reference/endpoints/directions/requests-and-return-types>
- Cadastro gratuito em `account.heigit.org` e chave de API (token).
- Cota do plano Standard gratuito (via buscas, trecho da página de planos): **Directions 2.000/dia e 40/min**; Isochrones 500/20; Matrix 500/40; Snap 2.000/100. Geocodificação **não aparece** na lista de planos; relato anedótico de fórum cita cota de geocode, mas não confirmado. Há valor divergente em listagem de terceiros (apis.io, ">8.000/dia"), tratado como não confiável. Reinício da cota a cada 24 h contados da primeira requisição.
- **Mudança importante:** `api.openrouteservice.org` foi **depreciado em 2026-04-28** em favor de `api.heigit.org`; desde 2026-08-27 o URL antigo recebe só **10% da cota**; o post cita duas datas de desligamento conflitantes (28/set e 2–6/nov de 2026). Use `api.heigit.org`.
- Limites por requisição (Directions): até 6.000 km, 50 waypoints, 3 rotas alternativas.
- Termos de uso detalhados (cache, não comercial): **não localizados** nas páginas lidas; a política de privacidade/"Further Legal Information" não foi aberta. Verificar antes de armazenar resultados em volume.
- Dados OSM → atribuição ODbL.
- Pedágio: ORS tem `avoid_features: ["tollways"]` para evitar pedágios; **não** retorna valor em R$ [não reverificado].

Requisição (padrão do API Playground; a doc de requests só lista os endpoints `POST /v2/directions/{profile}` e `GET /v2/directions/{profile}`) **[corpo/cabeçalho não reverificados]**:

```
POST https://api.heigit.org/openrouteservice/v2/directions/driving-car     # caminho base a confirmar
Authorization: <SUA_CHAVE>
Content-Type: application/json

{"coordinates": [[-46.6333,-23.5505],[-43.1729,-22.9068]]}
```

Resposta: `routes[0].summary.distance` (**m**) e `routes[0].summary.duration` (**s**) — unidades confirmadas na doc.

### 1.3 Valhalla público (FOSSGIS) — LIMITADA

- Fontes: <https://valhalla.github.io/valhalla/> , <https://valhalla.github.io/valhalla/api/route/api-reference/>
- Servidor demo mantido pela FOSSGIS e.V., "aberto ao público" com grafo do planeta; app em `valhalla.openstreetmap.de`, API HTTP em subdomínio como `valhalla1.openstreetmap.de`. Política de **uso justo** modelada em OSRM/Nominatim, com rate limit parcialmente aplicado; os números ficam numa discussão do GitHub que não foi lida. Um artigo de terceiros cita "1 chamada/usuário/s e 100/s no total" (não confirmado em fonte oficial).
- A doc pede cabeçalho identificador `X-Client-Id: nome-do-app` e aviso nas GitHub Discussions se for app publicado para usuários finais.
- Sem chave. Sem garantias (demo).
- Requisição `/route` (doc): `GET .../route?json={...}` com `"costing":"auto"`, `locations` (lat/lon), `units` (default km). Resposta: `trip.summary.length` (km por padrão, ou milhas conforme `units`), `time` (a doc lida **não** declara a unidade; na prática é segundos **[não reverificado]**), flag `has_toll`. Opção `use_tolls` (0–1, padrão 0.5).
- **Pedágio:** só a flag booleana `has_toll`; **a doc não indica valor monetário**.

### 1.4 GraphHopper — LIMITADA

- Fontes: <https://www.graphhopper.com/pricing/>, <https://docs.graphhopper.com/openapi/routing>, <https://docs.graphhopper.com/openapi/section/plans-and-rate-limits>
- Cadastro + chave obrigatória ("passando a chave como parâmetro de query"). Plano **Free: 500 créditos/dia**, **somente não comercial**, máx. **5 locais por requisição**, perfis limitados, sem modo flexível, sem SLA, suporte só por fórum. Uma rota simples (2–10 locais) custa 1 crédito (fonte secundária). `429` quando estoura cota; cabeçalhos `X-RateLimit-Limit` / `X-RateLimit-Credits`.
- Doc de roteamento diz que o POST `/route` oferece informações de pedágio; a página de preços não menciona pedágio em nenhum plano, então **não** assumir que o plano free devolve isso nem valores em R$.
- Preços pagos: valores conflitantes entre páginas; irrelevante aqui.

### 1.5 Ordem recomendada

1. Cache local (SQLite) → 2. OSRM demo (1 req/s) → 3. ORS com chave (`api.heigit.org`) → 4. haversine × fator rotulado.

---

## 2. Geocodificação gratuita

### 2.1 Nominatim (OSM) — VIÁVEL com disciplina

- Fontes: <https://operations.osmfoundation.org/policies/nominatim/>, <https://nominatim.org/release-docs/latest/api/Search/>
- Política (texto da fundação):
  - **Máximo absoluto de 1 requisição/segundo** (por app/site).
  - **User-Agent (ou Referer) válido que identifique a aplicação**; User-Agent padrão de biblioteca HTTP não serve. Não colocar nome, e-mail ou outros dados pessoais: usar nome genérico do app.
  - **Cache**: resultados em volume "devem ser cacheados"; repetir a mesma consulta pode levar a bloqueio.
  - **Autocomplete proibido** ("não implemente isso no cliente usando a API"). Buscar só ao submeter.
  - **Geocodificação em massa desencorajada**: tarefas pequenas e pontuais, thread única, máquina única; scripts longos/periódicos limitados a 4 req/min.
  - Proibido: consultas sistemáticas (grades de reverse-geocode), scraping, revenda.
  - Atribuição ODbL.
  - Cláusula sobre LLM/vibe-coding: a API pública não deve ser embutida como serviço genérico por plataformas desse tipo; código gerado deve respeitar todos os termos. Para app pessoal local com cache e 1 req/s, o uso é compatível.
  - Pode ser alterada ou retirada sem aviso.
- Sem chave, sem cadastro.

Requisição (doc, exemplo com `addressdetails`; adaptação com `countrycodes=br` ilustrativa):

```
GET https://nominatim.openstreetmap.org/search?q=Avenida+Paulista+1000+Sao+Paulo&format=jsonv2&limit=1&countrycodes=br&addressdetails=1
User-Agent: central-oportunidades-local/0.1
```

Exemplo da doc (padrão `format=jsonv2`): `https://nominatim.openstreetmap.org/search?addressdetails=1&q=bakery+in+berlin+wedding&format=jsonv2&limit=1`. Resposta (campos reais da doc, abreviada):

```json
[{"place_id":204751033,"osm_type":"way","osm_id":437595031,
  "lat":"52.54274275","lon":"13.36690305710228",
  "category":"shop","type":"bakery","importance":9.99999999995449e-06,
  "display_name":"Ditsch, Lindower Straße, ... 13347, Deutschland",
  "boundingbox":["52.5427201","52.5427654","13.3668619","13.3669442"],
  "address":{"road":"Lindower Straße","city":"Berlin","postcode":"13347","country_code":"de"}}]
```

Atenção: **`lat` e `lon` vêm como strings**; converter para número. `limit` máx. 40 (padrão 10). `address` só com `addressdetails=1`.

### 2.2 Photon (Komoot) — LIMITADA

- Fontes: <https://github.com/komoot/photon> (README), <https://github.com/komoot/photon/blob/master/docs/api-v1.md>
- Servidor público `https://photon.komoot.io`: grátis "enquanto o número de requisições ficar em limite razoável"; uso excessivo será limitado ou banido; sem garantia de disponibilidade; para volume, rodar instância própria. Sem limite numérico oficial (o "1 req/s" é só o padrão de um pacote R de terceiros). Sem chave.
- Parâmetros (doc): `q`, `limit`, `lang` (um idioma), `lat`/`lon` (viés de localização), `bbox` (minLon,minLat,maxLon,maxLat), `layer`, `osm_tag` (depreciado).
- Resposta: GeoJSON `FeatureCollection`; `features[].geometry.coordinates = [lon, lat]` (números); `properties` com name, street, housenumber, postcode, city/state/country, countrycode, osm_key/osm_value etc.
- Exemplo (formato da doc; URL de exemplo não está no README, montada pelo padrão `/api`): `GET https://photon.komoot.io/api/?q=Avenida+Paulista+1000&limit=1&bbox=-74,-34,-34,6` **[parâmetros reverificados na doc; URL completa não executada]**.
- Boa como fallback quando o Nominatim falhar; mesma disciplina de cache e sem autocomplete (embora o Photon seja desenhado para busca incremental, o servidor público é "demo/teste").

### 2.3 Open-Meteo Geocoding — LIMITADA (não serve para endereços)

- Fonte: <https://open-meteo.com/en/docs/geocoding-api>
- `GET https://geocoding-api.open-meteo.com/v1/search?name=Campinas&count=1&countryCode=BR&language=pt`
- Parâmetros: `name` (nome de lugar ou CEP/postal), `count` 1–100, `language`, `countryCode`, `format`. Dados **GeoNames**. Resposta: `results[]` com `id, name, latitude, longitude, elevation, feature_code, country_code, timezone, population, postcodes, country, admin1` (números, não strings).
- Só cidades/localidades e códigos postais; **não** endereço de rua. Uso não comercial grátis sem chave; comercial exige chave. Limites numéricos não estão na página de geocoding. Útil para "cidade → lat/lon" sem peso de política.

### 2.4 ORS geocoding (Pelias)

Não verificado nesta pesquisa (cota de geocode ausente da página de planos). Não recomendado como dependência.

---

## 3. Pedágios no Brasil — INDISPONÍVEL (manter "desconhecido")

- Busca (<https://developers.google.com/maps/documentation/routes/calculate_toll_fees> entre os resultados): o único serviço que a pesquisa mostra calculando pedágio com valor no Brasil é a **Google Routes API** (paga, chave Google — fora do escopo pedido) e o **Amazon Location Service** (faixa Premium, cobrado). Não foi encontrada API gratuita brasileira para o custo de pedágio. Qualp e Sem Parar não foram confirmados (sem documentação lida).
- Gratuitos fornecem no máximo **sinalização** (Valhalla `has_toll`; ORS permite evitar tollways), nunca **valor**.
- A ANTT publica tarifas por praça, o que permitiria cálculo manual por eixos, mas exigiria mapear praças→trecho (fora de escopo; risco de erro).
- Recomendação: campo `pedagio_reais = null` ("desconhecido") com, quando disponível, `tem_pedagio = true/false` via Valhalla; **não** estimar valor.

---

## 4. Preços de referência com links verificáveis

Princípio: guardar a URL de cada resultado e exibir como "referência encontrada em <URL>, não é preço confirmado".

### 4.1 Tavily Search — VIÁVEL

- Fontes: <https://docs.tavily.com/documentation/api-credits>, <https://docs.tavily.com/documentation/api-reference/endpoint/search>, <https://docs.tavily.com/documentation/rate-limits>
- Plano grátis (Researcher): **1.000 créditos/mês, sem cartão** (um help-center diz 4.000, aparentemente desatualizado). Busca básica = 1 crédito; avançada = 2. Limite: 100 req/min (chaves de desenvolvimento), até 1.000 (produção, em plano pago; esta parte é de fonte de terceiro).
- Há também modo "keyless" limitado (docs), não detalhado aqui.
- Requisição (doc):

```
POST https://api.tavily.com/search
Authorization: Bearer tvly-SUA_CHAVE
Content-Type: application/json

{"query": "preço monitor 24 polegadas", "max_results": 5, "include_domains": [], "search_depth": "basic"}
```

Resposta: `results[]` com `title`, `url`, `content`, `score`; também `query`, `answer`, `response_time`, `usage`, `request_id`. O preço precisa ser extraído do texto `content` (não é campo estruturado) — extração frágil; sempre mostrar a URL.

### 4.2 Brave Search API — LIMITADA

- Fontes: <https://brave.com/search/api/>, <https://api-dashboard.search.brave.com/app/documentation/web-search/get-started>
- Plano Search: **US$ 5 por 1.000 requisições**, **US$ 5 de crédito grátis por mês** (≈1.000 buscas), 50 req/s. **Exige cartão de crédito** (anti-abuso; créditos pré-pagos). Fontes sobre o antigo plano grátis de 2.000 consultas/mês divergem: relatos dizem que foi removido em fev/2026; a própria página mostra "até US$ 20" no topo e US$ 5 nos planos (inconsistência). Armazenar resultados: "sim, com plano custom" — o plano padrão não trata; evite persistir além do cache curto.
- Requisição (doc):

```
GET https://api.search.brave.com/res/v1/web/search?q=monitor+24+polegadas+preco&count=20&country=BR&search_lang=pt
X-Subscription-Token: SUA_CHAVE
```

Resposta: `web.results[]` com `title`, `url`, `description`.

### 4.3 SerpApi — LIMITADA

- Fonte: <https://serpapi.com/pricing>. Free: **250 buscas/mês**, 50/hora; Starter US$ 25/mês por 1.000. Cadastro necessário; termos de redistribuição não lidos. Serve como fallback pequeno.

### 4.4 Google Custom Search JSON API — INDISPONÍVEL

- Fonte: <https://developers.google.com/custom-search/v1/overview>: "fechada a novos clientes"; clientes existentes têm até **2027-01-01**; cota grátis seria 100 consultas/dia, US$ 5/1.000 até 10 mil/dia. Relatos (fórum) de 403 em projetos novos. Além disso o pedido original exclui chave do Google.

### 4.5 Bing Search API — INDISPONÍVEL

- Fonte: <https://learn.microsoft.com/en-us/lifecycle/announcements/bing-search-api-retirement>. Aposentada em **2025-08-11** (Bing Search e Custom Search), sem novas assinaturas; alternativa da Microsoft é Grounding with Bing (Azure AI), sem resultados brutos.

### 4.6 DuckDuckGo — INDISPONÍVEL

- Não há API oficial de busca web; a única oficial é a Instant Answer (resumos/definições, não resultados ranqueados). Raspagem do HTML é não oficial, frágil e de termos não confirmados (nenhum texto primário de ToS foi lido). Não usar.

### 4.7 Mercado Livre — INDISPONÍVEL (na prática, busca pública)

- Fontes: <https://developers.mercadolivre.com.br/pt-br/itens-e-buscas> (a WebFetch retornou 403), resultados de busca de <https://developers.mercadolivre.com.br/pt-br/erro-403>, e relatos em <https://github.com/RafaPato/Loja-Pato-Stuido-3d/issues/5> e Reclame AQUI.
- Documentação (abr/2025): `/sites/$SITE_ID/search` é recurso público historicamente, mas todos os exemplos atuais enviam `Authorization: Bearer $ACCESS_TOKEN`, e o guia de segurança recomenda enviar token em toda chamada. Filtro por vendedor (`seller_id`) está sendo substituído por `/users/{id}/items/search`.
- Situação em 2026: **relatos independentes (a partir do início de 2026; issue datada de 2026-09-11) de HTTP 403 em `/sites/MLB/search`, inclusive com token OAuth válido**, enquanto `/users/me` e alguns endpoints de catálogo funcionam. Suspeita (não confirmada) de exigir participação em programa de parceiros. Erro típico de política: `PA_UNAUTHORIZED_RESULT_FROM_POLICIES / blocked_by: PolicyAgent` quando falta permissão funcional do app. Resposta oficial do Mercado Livre não foi encontrada.
- Tentei uma requisição direta (WebFetch) a `https://api.mercadolibre.com/sites/MLB/search?q=notebook&limit=1`: **HTTP 403** (consistente com os relatos; sem corpo legível).
- Termos de uso/cota da API: não lidos (página bloqueada).
- Recomendação: não depender. Se quiser tentar, registrar app em developers.mercadolivre.com.br, usar token e tratar 403 como "indisponível", com fallback para Tavily/busca por link manual.

### 4.8 Combinação recomendada

Tavily (principal, 1.000/mês) + entrada manual de link/preço pelo usuário. Brave/SerpApi como reserva consciente de cartão/cota. Sempre salvar `url`, `data_da_consulta` e o trecho do snippet.

---

## 5. Distância em linha reta (haversine) e tortuosidade — VIÁVEL (aproximação)

Fórmula (raio médio da Terra R = 6.371 km; ângulos em radianos):

```
a = sin²(Δφ/2) + cos(φ1)·cos(φ2)·sin²(Δλ/2)
d = 2·R·asin(√a)
```

Código (JavaScript/Node):

```js
const R = 6371;                       // km, raio médio
const rad = d => d * Math.PI / 180;
function haversineKm(lat1, lon1, lat2, lon2) {
  const dφ = rad(lat2 - lat1), dλ = rad(lon2 - lon1);
  const a = Math.sin(dφ/2)**2 + Math.cos(rad(lat1)) * Math.cos(rad(lat2)) * Math.sin(dλ/2)**2;
  return 2 * R * Math.asin(Math.sqrt(a));
}
// Aproximação rotulada: distância_estrada ≈ haversine × FATOR_TORTUOSIDADE
```

Erro típico do modelo esférico: até ~0,5% (Terra é elipsoide). Desprezível frente à tortuosidade.

Fator de tortuosidade (circuity, "detour index" = distância pela rede ÷ distância reta):
- Fontes: <https://arxiv.org/pdf/1708.00836>, <https://dspace.mit.edu/bitstream/1721.1/122268/1/2019_Merchan_QuanityingCircuity.pdf>, <https://arxiv.org/pdf/2305.09194>.
- Valores relatados: cerca de **1,34** para rodovias em ~300 cidades europeias; ~1,5 em redes urbanas densas/irregulares (ex.: Teerã 1,52). O fator **diminui com a distância** (trechos longos são mais retos).
- Não encontrei fonte para o intervalo "1,2–1,3" como padrão; é plausível para viagens longas em malha regular, mas é inferência minha. **Não achei fonte específica para o Brasil.**
- Sugestão: usar **1,3** como padrão, faixa **1,2 a 1,5** (menor para longas distâncias, maior para urbano/relevo), e **calibrar** com amostras reais do OSRM/ORS do próprio histórico do usuário (razão média OSRM÷haversine).
- Rotular na interface: "estimativa por linha reta × fator (aproximação, não rota real)", mostrar a faixa (ex.: 1,2–1,5) e nunca misturar com distância de rota real no mesmo campo sem marcação (`origem_distancia = "haversine_estimada" | "osrm" | "ors"`).
- O tempo de viagem não deve ser derivado só disto sem velocidade média assumida e rotulada.

---

## Lista de URLs consultadas

- OSRM demo: https://github.com/Project-OSRM/osrm-backend/wiki/Demo-server
- OSRM política: https://github.com/Project-OSRM/osrm-backend/wiki/API-Usage-Policy
- OSRM API: https://project-osrm.org/docs/v5.24.0/api/
- ORS: https://openrouteservice.org/?p=176 · https://giscience.github.io/openrouteservice/hosted-api-restrictions · https://ask.openrouteservice.org/t/reducing-the-quota-of-deprecated-api-api-openrouteservice-org/8013 · https://giscience.github.io/openrouteservice/api-reference/endpoints/directions/requests-and-return-types
- Valhalla: https://valhalla.github.io/valhalla/ · https://valhalla.github.io/valhalla/api/route/api-reference/
- GraphHopper: https://www.graphhopper.com/pricing/ · https://docs.graphhopper.com/openapi/routing · https://docs.graphhopper.com/openapi/section/plans-and-rate-limits
- Nominatim: https://operations.osmfoundation.org/policies/nominatim/ · https://nominatim.org/release-docs/latest/api/Search/
- Photon: https://github.com/komoot/photon · https://raw.githubusercontent.com/komoot/photon/master/docs/api-v1.md
- Open-Meteo: https://open-meteo.com/en/docs/geocoding-api
- Tavily: https://docs.tavily.com/documentation/api-credits · https://docs.tavily.com/documentation/api-reference/endpoint/search
- Brave: https://brave.com/search/api/ · https://api-dashboard.search.brave.com/app/documentation/web-search/get-started
- SerpApi: https://serpapi.com/pricing
- Google CSE: https://developers.google.com/custom-search/v1/overview
- Bing: https://learn.microsoft.com/en-us/lifecycle/announcements/bing-search-api-retirement
- Mercado Livre: https://developers.mercadolivre.com.br/pt-br/erro-403 · https://github.com/RafaPato/Loja-Pato-Stuido-3d/issues/5
- Pedágio (Google Routes, referência de que existe só em serviço pago): https://developers.google.com/maps/documentation/routes/calculate_toll_fees
- Tortuosidade: https://arxiv.org/pdf/1708.00836 · https://dspace.mit.edu/bitstream/1721.1/122268/1/2019_Merchan_QuanityingCircuity.pdf
