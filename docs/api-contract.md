# Contrato da API local

Base: `http://127.0.0.1:47831`. JSON camelCase. Só aceita `Host` 127.0.0.1/localhost/[::1]. Toda requisição que muda estado (POST/PUT/DELETE) exige o header `X-Central: 1` (força preflight CORS, que o servidor nega) e, se houver `Origin`, ele deve ser a própria origem local. Erros: HTTP 4xx/5xx com `{ "error": { "code": "string", "message": "pt-BR" } }`.

Tipos auxiliares: `Kind = "known" | "estimated" | "unknown"`. Datas ISO-8601 UTC. Moeda sempre BRL; `null` = desconhecido (nunca 0).

## Saúde / sessão
- `GET /api/health` → `{ status:"ok", version, dataDir, startedAt }`

## Perfis
`Profile`:
```json
{
  "id": 1, "name": "Notebook para edição", "description": "texto livre em linguagem natural",
  "params": { "keywords": ["notebook"], "minPrice": null, "maxPrice": 4000, "location": "Campinas, SP",
              "radiusKm": 50, "mustHave": ["16 GB RAM"], "niceToHave": ["SSD"], "condition": "any|new|used" },
  "budgetTotal": 4500,
  "sources": ["manual", "olx", "facebook-marketplace"],
  "frequencyMinutes": 360,
  "paused": false,
  "ai": { "provider": "inherit|codex-cli|claude-cli|openai-api|anthropic-api", "model": "string|null" },
  "origin": { "label": "string", "lat": -22.9, "lon": -47.06 } ,
  "lastRunAt": "iso|null", "nextRunAt": "iso|null",
  "lastRun": { "id": 9, "status": "pending|running|succeeded|partial|failed", "startedAt": "iso", "finishedAt": "iso|null",
               "summary": "string|null", "sourceStatus": [ { "source": "olx", "status": "ok|partial|unavailable|skipped|error", "message": "string" } ] },
  "counts": { "total": 0, "new": 0, "favorite": 0, "discarded": 0, "purchased": 0, "irrelevant": 0 }
}
```
`sourceStatus.status = "partial"`: a fonte respondeu, mas parte das páginas dos anúncios não pôde ser lida (bloqueio, remoção, limite). A `message` traz encontrados, úteis, ignorados por tipo/região, sem preço, leituras ok/falhas e quantas extrações Tavily foram usadas (ver `docs/BUSCA-INDEXADA.md`).
`counts.irrelevant`: resultados indexados ocultados automaticamente; não entram nos demais totais.
(`origin` pode ser `null` → usa a origem das configurações.)

- `GET /api/profiles` → `Profile[]`
- `POST /api/profiles` (corpo = Profile sem id/campos calculados) → `Profile` 201
- `GET /api/profiles/{id}` / `PUT /api/profiles/{id}` / `DELETE /api/profiles/{id}` (DELETE → 204; apaga só associações do perfil, não os anúncios canônicos)
- `POST /api/profiles/{id}/run` → `{ run: Run }` 202. Se já houver execução pendente/rodando: 200 com a execução existente (`alreadyActive: true`).
- `POST /api/profiles/{id}/pause` / `POST /api/profiles/{id}/resume` → `Profile`
- `GET /api/profiles/{id}/runs` → `Run[]` (últimas 30). `Run` = formato de `lastRun`.

## Anúncios por perfil
`Listing` (visão do anúncio dentro de UM perfil):
```json
{
  "id": 12, "profileId": 1, "source": "manual", "sourceId": "string", "url": "https://...|null",
  "title": "string", "price": 3500.0, "currency": "BRL", "location": "string|null", "description": "string|null",
  "imageUrls": ["https://..."], "collectedAt": "iso", "firstSeenAt": "iso", "lastSeenAt": "iso",
  "state": "new|favorite|discarded|purchased",
  "indexed": false, "irrelevantReason": "string|null",
  "priceHistory": [ { "at": "iso", "price": 3800.0 } ],
  "analysis": null, "analysisOutdated": false
}
```
`analysisOutdated = true`: existe análise, mas de uma versão anterior do anúncio (os dados mudaram depois dela, inclusive por leitura feita em outro perfil que compartilha o anúncio). Nesse caso `analysis` vem `null`: ela não é exibida como atual nem tem posição no ranking (e não desloca as demais) até a reanálise; o histórico continua em `/analyses`.
`indexed = true`: resultado de busca indexada (não importado manualmente); preço, local e descrição vêm da web e devem ser confirmados no anúncio (a UI mostra "preço encontrado, confirme no anúncio"). O custo do anúncio no ranking é `estimated`, nunca `known`.
`irrelevantReason` preenchido: a Central ocultou o resultado da lista principal por ser claramente de outro tipo de item ou de região muito fora do raio (nada é apagado).
`analysis` (quando existir; sempre a versão mais recente):
```json
{
  "id": 3, "version": 2, "createdAt": "iso", "provider": "codex-cli|claude-cli|openai-api|anthropic-api|none", "model": "string|null",
  "score": 74.5, "confidence": "low|medium|high", "rank": 1,
  "summary": "string (pt-BR)",
  "requirements": [ { "text": "16 GB RAM", "status": "met|unmet|unknown", "note": "string|null" } ],
  "costs": {
    "listing":  { "value": 3500, "kind": "known" },
    "upgrades": { "value": 300, "kind": "estimated", "items": [ { "name": "SSD 1TB usado", "value": 300, "kind": "estimated", "note": "string|null" } ] },
    "travel":   { "value": 42.5, "kind": "estimated", "distanceKm": 30.2, "durationMin": 40, "method": "route|straight-line|unknown", "tollsKnown": false, "note": "string|null" },
    "total":    { "value": 3842.5, "kind": "estimated", "unknownParts": ["pedágios"] },
    "budget":   { "limit": 4500, "remaining": 657.5, "excess": 0 }
  },
  "references": [ { "title": "string", "url": "https://...", "price": 3600, "condition": "new|used|unknown", "retrievedAt": "iso", "source": "string", "attributes": "string|null" } ],
  "comparablePrice": { "median": 3900, "count": 3, "deltaPct": -10.3 },
  "uncertainties": ["string"],
  "priceSuspicion": "string|null",
  "components": [ { "key": "requirements", "label": "Requisitos", "points": 28, "max": 35, "note": "string" } ],
  "warnings": ["string"]
}
```
`costs.*.value` pode ser `null` com `kind:"unknown"`. `budget` é `null` se o perfil não tem orçamento.

- `GET /api/profiles/{id}/listings?state=new|favorite|discarded|purchased|irrelevant|all&sort=rank|price|recent` → `Listing[]` (rank ascendente = melhor; sem análise ao final). Sem `state`: todos exceto descartados e ocultados. `irrelevant`: só os ocultados automaticamente. `all` explícito: tudo.
- `PUT /api/profiles/{id}/listings/{listingId}/state` corpo `{ "state": "favorite" }` → `Listing`
- `POST /api/profiles/{id}/listings/{listingId}/reanalyze` → `Listing` (nova versão; versões anteriores preservadas)
- `GET /api/profiles/{id}/listings/{listingId}/analyses` → histórico de análises (`analysis[]`)
- `POST /api/profiles/{id}/import` — importação assistida (usuário cola dados de um anúncio que ele mesmo abriu): corpo `{ "url": "https://...|null", "title": "...", "price": 3500|null, "location": "...|null", "description": "...|null", "source": "olx|facebook-marketplace|manual" }` → `Listing` 201 (deduplica por `source`+id derivado da URL ou hash)

## Configurações
```json
{
  "ai": { "provider": "none|codex-cli|claude-cli|openai-api|anthropic-api", "model": "string|null" },
  "travel": { "origin": { "label": "string", "lat": -22.9, "lon": -47.06 } , "consumptionKmPerL": 12, "fuelPricePerL": 6.2, "roundTrip": true },
  "search": { "provider": "none|tavily" },
  "secrets": { "openai": false, "anthropic": false, "search": false },
  "schedulerEnabled": true
}
```
- `GET /api/settings` / `PUT /api/settings` (não aceita segredos)
- `PUT /api/settings/secrets` corpo `{ "name": "openai|anthropic|search", "value": "string|null" }` → `{ "secrets": {...} }` (valor nunca é devolvido; `null` apaga; guardado com DPAPI do usuário)
- `GET /api/ai/providers` → `[ { "id": "codex-cli", "label": "Codex CLI", "available": true, "detail": "versão / motivo", "models": ["..."], "cost": "string pt-BR" } ]`
- `GET /api/ai/models?provider=openai-api|anthropic-api` → `{ "models": ["..."] }` (consulta a API do provedor; erro recuperável se sem chave)
- `POST /api/geocode` corpo `{ "query": "Campinas, SP" }` → `{ "results": [ { "label", "lat", "lon" } ] }` (Nominatim; cache; ≤1 req/s)
- `GET /api/sources` → `[ { "id": "olx", "label": "OLX", "feasibility": "viable|limited|unavailable", "mode": "string", "note": "pt-BR", "searchUrlTemplate": "string|null" } ]`
- `POST /api/profiles/{id}/search-links` → `{ "links": [ { "source": "olx", "label": "...", "url": "https://..." } ] }` (links de busca para o usuário abrir no próprio navegador)
- `POST /api/maintenance/backup` → `{ "path": "string" }`

## Eventos
Sem websocket: a UI faz polling de `GET /api/profiles` (a cada 5 s enquanto houver `lastRun.status` em `pending|running`, senão 30 s).
