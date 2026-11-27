# Integração de IA para app local no Windows: Codex CLI, Claude Code CLI e APIs (OpenAI / Anthropic)

Data da pesquisa: 2026-11-27. Fontes: apenas documentação oficial (URLs ao final de cada seção).
Convenção: **[VERIFICADO]** = lido na doc oficial nesta data; **[INFERIDO]** = deduzido ou vindo de conhecimento geral, precisa de teste local; **[NÃO CONFIRMADO]** = a doc lida não cobre.
Nenhuma credencial foi acessada ou exibida. Os exemplos usam apenas variáveis de ambiente (`$OPENAI_API_KEY`, `$ANTHROPIC_API_KEY`, `CODEX_API_KEY`).

Aviso sobre nomes de modelos: os IDs abaixo (ex.: `gpt-6.2-astra`, `claude-sonnet-5-5`) são os que aparecem na doc em 2026-11-27. Não os fixe no código. Liste via `GET /v1/models` (seção c/d) e deixe o usuário escolher.

---

## 0. Resumo de viabilidade

| Integração | Classificação | Por quê (curto) |
|---|---|---|
| API Anthropic (chave de API, Messages + structured outputs + web_search) | **VIÁVEL** | Caminho oficial e sem ambiguidade de termos. Pago por token. |
| API OpenAI (chave de API, Responses + structured outputs + web_search) | **VIÁVEL** | Idem. Pago por token. |
| Codex CLI com **API key** (`CODEX_API_KEY`) | **VIÁVEL** | A doc recomenda API key para automação. Cobrado a preços de API. |
| Codex CLI com **login ChatGPT** (assinatura) | **LIMITADA** | Funciona (`codex exec` reutiliza o login salvo), mas a doc empurra API key para automação e trata `auth.json` como segredo. Uso scriptado contra a franquia do plano não é descrito como suportado de forma explícita. Bug conhecido de sandbox no Windows nativo. |
| Claude Code CLI (`claude -p`) com **API key** (`--bare`) | **VIÁVEL** | Caminho oficial para scripts/SDK. Pago por token. |
| Claude Code CLI (`claude -p`) com **assinatura** (OAuth Pro/Max) em app próprio | **LIMITADA, risco de termos** | Termos oficiais: desenvolvedores que constroem produtos devem usar API key; é proibido rotear requisições por credenciais de plano em nome de terceiros. A exceção é o próprio usuário logando seu plano no binário Claude Code **não modificado**. Política mudou várias vezes em 2026 (ver 2.5). |
| "Login com conta Claude/ChatGPT" dentro do nosso app (coletar/guardar tokens OAuth) | **INDISPONÍVEL / PROIBIDO** | Anthropic proíbe coletar, armazenar ou intermediar credenciais/sessões Claude.ai. Para OpenAI, tokens do `auth.json` são tratados como senha. Nunca ler/copiar esses arquivos no app. |

Recomendação prática: oferecer **provedores por chave de API** como padrão (Anthropic e/ou OpenAI) e tratar CLIs como opcionais e "traga o seu login", sem nunca tocar nas credenciais deles (o app apenas chama o binário que o próprio usuário já autenticou).

---

## 1. Codex CLI (OpenAI)

Fontes:
- https://learn.chatgpt.com/docs/non-interactive-mode (redireciona de developers.openai.com/codex/noninteractive)
- https://learn.chatgpt.com/docs/developer-commands?surface=cli (referência da CLI)
- https://learn.chatgpt.com/docs/auth
- https://learn.chatgpt.com/docs/auth/ci-cd-auth
- https://learn.chatgpt.com/docs/web-search.md
- https://learn.chatgpt.com/docs/pricing
- https://developers.openai.com/codex/windows e https://learn.chatgpt.com/docs/windows/windows-sandbox

### 1.1 Modo não interativo `codex exec` [VERIFICADO]

- Prompt é argumento posicional. `-` força ler o prompt inteiro da stdin: `cat prompt.txt | codex exec -`. Se omitir o argumento, também lê da stdin. Com stdin + argumento, o argumento é a instrução e a stdin vira contexto extra.
- Exemplo oficial: `generate_prompt.sh | codex exec - --json > result.jsonl`.
- Por padrão a sandbox de `codex exec` é somente leitura ("Sandbox runs are read-only by default"). `--full-auto` não é mais suportado.
- Código de saída e erros: não documentados com detalhe na página lida. [NÃO CONFIRMADO]

### 1.2 Flags relevantes [VERIFICADO na tabela de `codex exec`]

| Flag | Descrição (doc) |
|---|---|
| `--model`, `-m` | Sobrescreve o modelo configurado nesta execução. |
| `--sandbox`, `-s` | `read-only`, `workspace-write` ou `danger-full-access`. |
| `--json` | Eventos JSON Lines em stdout (`thread.started`, `turn.started`, `turn.completed`, `turn.failed`, `item.*`, `error`). |
| `--output-schema <arquivo>` | Caminho de um JSON Schema para a resposta final. |
| `--output-last-message`, `-o <arquivo>` | Grava só a mensagem final no arquivo (também imprime em stdout). |
| `--search` | Flag **global** (não está na tabela de `exec`): liga busca web ao vivo (`web_search = "live"`). Default é `"cached"`. |
| `--skip-git-repo-check` | Permite rodar fora de repositório Git. |
| `--ephemeral` | Não persiste arquivos de sessão (rollout) em disco. |
| `--ignore-user-config` | Não carrega `$CODEX_HOME/config.toml` (a autenticação ainda usa `CODEX_HOME`). |
| `--ignore-rules` | Ignora arquivos `.rules` de execpolicy do usuário/projeto. |
| `-c, --config` | Override de configuração inline (repetível). |
| `--trust` | Salva confiança no projeto (carrega config e MCP do projeto). Evitar. |

A doc diz que um prompt é obrigatório ao usar imagens, `--output-schema`, `--output-last-message` ou `--ephemeral`. [VERIFICADO]

### 1.3 Saída estruturada [VERIFICADO / INFERIDO]

Exemplo oficial:

```
codex exec "Extract project metadata" --output-schema ./schema.json -o ./project-metadata.json
```

- O app deve gravar o schema em arquivo temporário e ler o arquivo de `-o` (ou o último evento `item.*` do `--json`).
- [INFERIDO] As regras do schema provavelmente seguem as de Structured Outputs da OpenAI (`additionalProperties: false` em todo objeto, todas as propriedades em `required`; ver 3.3). A doc do Codex lida não lista as restrições. Teste localmente.
- [INFERIDO] Valide sempre o JSON final no app (parse + validação de schema), mesmo com `--output-schema`.

### 1.4 Busca na web [VERIFICADO]

Valores de `web_search` (config.toml): `cached` (padrão; índice mantido pela OpenAI), `live` (igual a `--search`), `disabled`, e `indexed` (aparece em uma página, não em todas). Em sandbox de acesso total (`--yolo`/`danger-full-access`), o padrão vira `live`.

Pontos de segurança da doc: "Treat all web results as untrusted input"; o modo cached reduz, mas não elimina, o risco de prompt injection; a busca é uma ferramenta hospedada, separada da rede dos comandos locais, e continua disponível mesmo com rede de comandos desligada.

[NÃO CONFIRMADO] Posição exata do `--search` com `exec` (`codex --search exec ...` vs `codex exec --search ...`). Como alternativa documentada, use `-c web_search="live"`. Teste com `codex exec --help`.

### 1.5 Autenticação e termos [VERIFICADO]

- Dois métodos: login ChatGPT (assinatura) ou API key (cobrança por uso a preços de API). Cache do login em `~/.codex/auth.json` ou no cofre do SO (`cli_auth_credentials_store`: `file`, `keyring`, `auto`, `ephemeral`). "Treat `~/.codex/auth.json` like a password."
- `codex exec` reutiliza a autenticação salva. Para uma execução: `CODEX_API_KEY=<chave> codex exec --json "..."` (funciona com `codex exec`, `codex review`, SDK TypeScript).
- Citações da doc: "Use API key authentication for programmatic Codex CLI workflows, such as CI/CD jobs." / "API keys are still the recommended default for automation." / "Don't expose Codex execution in untrusted or public environments."
- Login ChatGPT em CI/automação é "opção avançada para runners confiáveis"; um `auth.json` por runner ou por fila serializada, nunca compartilhado entre jobs concorrentes; proibido para repositórios públicos/open source.
- Não defina `OPENAI_API_KEY`/`CODEX_API_KEY` como variável global de job quando o código executado vem do repositório.
- Planos ChatGPT (Free/Go/Plus/Pro/Business/Edu/Enterprise) incluem Codex com franquia de uso; sessões com API key usam "separate API pricing, not your ChatGPT allowance". A página de preços não afirma explicitamente que execuções scriptadas/não supervisionadas podem consumir a franquia do plano. [NÃO CONFIRMADO]
- Restrições de termos de serviço para "uso programático" além das orientações acima: não encontradas na documentação lida. [NÃO CONFIRMADO] Consulte os Termos de Uso da OpenAI antes de distribuir o app.

### 1.6 Windows [VERIFICADO / INFERIDO]

- Há sandbox nativa no Windows (modos `elevated`, preferido, e `unelevated`, fallback). Windows 11 é a base recomendada; Windows 10 1809+ em "best effort".
- Issues públicas do GitHub (ex.: openai/codex#34958) reportam que em Windows nativo `--sandbox workspace-write` tratou escritas no workspace como somente leitura em build alpha. Para nosso caso (read-only) é o modo padrão, mas **teste a CLI instalada**. A alternativa é WSL, o que complica o app.
- Instalação por npm (`@openai/codex`) aparece em relatos de usuários, e a doc oficial cita `winget install Codex -s msstore` no app. Não há como saber de antemão se o binário é `codex.exe` ou um shim `codex.cmd` (ver seção 5).

### 1.7 Comando recomendado (somente leitura, prompt por stdin, resposta em arquivo)

```
codex exec --sandbox read-only --ephemeral --skip-git-repo-check ^
  --model <ID_DO_MODELO> --output-schema <schema.json> -o <saida.json> -
```
(prompt entra pela stdin do processo filho; cwd = pasta temporária vazia). [INFERIDO a combinação; cada flag foi verificada isoladamente]

Custo: com API key, preços de API do modelo escolhido (ver 3.4). Com login ChatGPT, consome a franquia do plano (limites em mensagens por janela de 5 h e semanais, "não são limites fixos").

---

## 2. Claude Code CLI (Anthropic)

Fontes:
- https://code.claude.com/docs/en/headless
- https://code.claude.com/docs/en/cli-reference
- https://code.claude.com/docs/en/legal-and-compliance
- https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan
- https://support.claude.com/en/articles/11145838-using-claude-code-with-your-pro-or-max-plan
- https://www.theregister.com/2026/02/20/anthropic_clarifies_ban_third_party_claude_access (cobertura jornalística, fonte secundária)

### 2.1 Modo `-p/--print` [VERIFICADO]

- `claude -p "prompt"` roda não interativo. Sai com 0 em sucesso e diferente de 0 em falha. Falha dentro da execução (ex.: sem autenticação) é impressa como resultado em stdout.
- Aceita stdin: `cat arquivo | claude -p 'instrução'`. A stdin é limitada a 10 MB. Se não conseguir ler a stdin, avisa em stderr e continua com o prompt da linha de comando.
- `--output-format`: `text` (padrão), `json`, `stream-json`. Com `json`, o payload tem `result`, `session_id`, uso e `total_cost_usd` (estimativa do cliente, pode diferir da fatura).
- `--json-schema '<schema>'` (com `-p`): resposta validada fica em `structured_output`. Se a execução terminar sem saída válida (ex.: recusa), o campo **não existe**: verifique a presença antes de usar. O keyword `format` é aceito só como anotação, sem validação no cliente.
- `--model`: alias (`sonnet`, `opus`, `haiku`, `fable`) ou nome completo (ex.: `claude-sonnet-5`).
- `--max-turns N` (somente `-p`), `--max-budget-usd N` (somente `-p`, estimativa; pode ultrapassar), `--no-session-persistence` (somente `-p`).
- Permissões: `--allowedTools` (executa sem perguntar), `--disallowedTools` (nome simples remove a ferramenta do contexto; `"*"` remove todas), `--tools ""` (desativa todas as ferramentas embutidas; não afeta MCP, para isso `--disallowedTools "mcp__*"`), `--permission-mode` (`default|acceptEdits|plan|auto|dontAsk|bypassPermissions|manual`). `dontAsk` nega tudo que pediria permissão. Desde v2.1.302, `-p` sem modo definido começa em modo Manual (chamadas que precisam de aprovação são negadas).
- `--permission-prompts none` (v2.1.259+) nega prompts em execuções não assistidas.
- `--bare` (recomendado pela doc para scripts): não carrega hooks, skills, plugins, MCP, memória, CLAUDE.md; **não usa assinatura (OAuth/keychain)**: exige `ANTHROPIC_API_KEY` ou `apiKeyHelper`.
- `--safe-mode`: desativa todas as customizações (CLAUDE.md, skills, plugins, hooks, MCP...), mas "autenticação, seleção de modelo, ferramentas e permissões funcionam normalmente", ou seja, **mantém o login de assinatura**. Útil quando se quer assinatura sem herdar o CLAUDE.md/hooks da pasta. [VERIFICADO na descrição da flag]
- Sem `--bare`, `claude -p` executa hooks do `.claude/settings.json` do cwd e conecta servidores do `.mcp.json`, mesmo em pasta nunca confiada. Rode sempre em pasta temporária vazia e com `--bare` ou `--safe-mode`.

### 2.2 Exemplos (corpo mínimo)

Saída estruturada com API key, sem ferramentas, sem persistência: [combinação INFERIDA; flags verificadas]

```
claude --bare -p --tools "" --max-turns 1 --no-session-persistence ^
  --model sonnet --output-format json ^
  --json-schema "{\"type\":\"object\",\"properties\":{\"titulo\":{\"type\":\"string\"}},\"required\":[\"titulo\"]}"
```
(prompt pela stdin; ler `.structured_output` e `.total_cost_usd` do JSON de stdout). Observação: `--max-turns 1` pode ser baixo demais se a implementação de `--json-schema` usar um turno extra. [NÃO CONFIRMADO] Teste e use 2-3 se der erro de limite de turnos.

Exemplo oficial da doc para extrair:
```
claude -p "Extract the main function names from auth.py" --output-format json --json-schema '{"type":"object","properties":{"functions":{"type":"array","items":{"type":"string"}}},"required":["functions"]}'
```
(aspas simples são de shell POSIX; no Windows use o array de argumentos do processo, sem shell, ver seção 5.)

### 2.3 Autenticação: assinatura vs API key [VERIFICADO]

- Se `ANTHROPIC_API_KEY` estiver no ambiente, o Claude Code a usa **em vez da assinatura** (cobrança de API). Em `--bare`, nunca lê OAuth/keychain.
- Limites da assinatura são compartilhados entre Claude e Claude Code (janela de 5 h e semanal).

### 2.4 Termos atuais (página legal oficial, lida em 2026-11-27) [VERIFICADO]

- "OAuth authentication is intended exclusively for purchasers of Claude Free, Pro, Max, Ultra, Team, and Enterprise subscription plans and is designed to support ordinary use of Claude Code and other native Anthropic applications."
- "Developers building products or services that interact with Claude's capabilities, including those using the Agent SDK, should use API key authentication through Claude Console or a supported cloud provider. Anthropic does not permit third-party developers to offer Claude.ai login into their own applications, or to route requests through Free, Pro, Max, or Ultra plan credentials on behalf of their users. Moreover, developers may not collect, store, or intermediate Claude.ai credentials or session tokens."
- Exceção expressa: não impede "an end user from signing in to the unmodified Claude Code binary with their own Claude subscription".
- "Advertised usage limits for Pro, Max, and Ultra plans assume ordinary, individual usage of Claude Code and the Agent SDK."
- Anthropic "may enforce these restrictions without prior notice".

### 2.5 Histórico e situação do uso de `claude -p`/Agent SDK com assinatura [VERIFICADO + FONTE SECUNDÁRIA]

- Artigo de suporte (atualizado): "when you're signed in with your Claude plan, the Claude Agent SDK and `claude -p` still draw from your subscription limits." Atualização de 15/06/2026 pausou mudanças anunciadas antes ("Nothing changed for subscribers"); atualização de 07/10/2026 introduziu créditos mensais de API para Max/Ultra/Team, que só valem ao usar **chave de API** de uma organização Console vinculada (não ao logar com o plano). Há também a nota "for now" para apps de terceiros que usam o Agent SDK com assinatura.
- Fevereiro/2026 (The Register, secundária): Anthropic explicitou que usar tokens OAuth de planos em outros produtos/ferramentas/serviços, incluindo o Agent SDK, viola os Termos de Consumidor. Uma busca web trouxe relatos (não confirmados em fonte oficial) de mudanças em abril/maio de 2026. A política **oscilou ao longo do ano**.
- Conclusão: **classificar como LIMITADA e instável**. Um app local que apenas executa o `claude` oficial já logado pelo próprio usuário, em máquina do usuário e uso individual, está no caminho descrito como exceção, mas não há garantia contratual de que isso permanecerá ("for now"). Não redistribuir, não revender, não usar a assinatura de uma pessoa para servir outras (viola explicitamente).

### 2.6 Custo e riscos (Claude CLI)

- Assinatura: sem custo marginal por chamada, mas consome a franquia e pode ser limitado/alterado pela Anthropic. Risco regulatório/termos listado acima.
- API key via CLI: preço por token (seção 4.5) + overhead do prompt de sistema do Claude Code (maior que chamar a API direta). Para extração/classificação simples, a API direta é mais barata e previsível.
- Riscos operacionais: carregar hooks/MCP/CLAUDE.md do diretório de trabalho (mitigar com `--bare`/`--safe-mode` e cwd vazio); tempo de inicialização; versões antigas do binário rejeitam flags novas (`--permission-prompts` exige v2.1.259+) — detectar com `claude --version`.

---

## 3. API OpenAI

Fontes:
- https://developers.openai.com/api/reference/resources/models/methods/list
- https://developers.openai.com/api/docs/guides/text
- https://developers.openai.com/api/docs/guides/structured-outputs
- https://developers.openai.com/api/docs/guides/tools-web-search
- https://developers.openai.com/api/docs/pricing
- https://developers.openai.com/api/docs/models

### 3.1 Listar modelos [VERIFICADO]

```
curl https://api.openai.com/v1/models -H "Authorization: Bearer $OPENAI_API_KEY"
```
Resposta: `{"object":"list","data":[{"id":"...","object":"model","created":<unix s>,"owned_by":"..."}]}` e campo opcional `shutdown_date` (string ou null). Não há campos de capacidade: o app precisa de uma lista curada/heurística para filtrar modelos de texto (a lista inclui outros tipos, como imagem e áudio). [INFERIDO]

### 3.2 Responses API, corpo mínimo [VERIFICADO]

```
curl "https://api.openai.com/v1/responses" \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer $OPENAI_API_KEY" \
  -d '{"model":"gpt-6.2-astra","input":"Write a one-sentence bedtime story about a unicorn."}'
```
Texto gerado: SDKs oferecem `output_text`; no JSON cru está em `output[]` (item `type:"message"`) → `content[]` → entradas `output_text` → `text`. A doc avisa: "It is not safe to assume that the model's text output is present at `output[0].content[0].text`." O array `output` pode conter também itens de raciocínio e chamadas de ferramenta. Os parâmetros `instructions`, `max_output_tokens`, `store`, `reasoning.effort` existem na API, mas **não foram confirmados** nas páginas lidas (a referência tem 560 mil caracteres e só os primeiros 100 mil foram lidos). [NÃO CONFIRMADO]

### 3.3 Structured outputs [VERIFICADO]

Exemplo oficial (Responses API, `text.format`):

```
curl https://api.openai.com/v1/responses \
  -H "Authorization: Bearer $OPENAI_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{
    "model": "gpt-6.2-astra",
    "input": [
      {"role": "system", "content": "You are a helpful math tutor. Guide the user through the solution step by step."},
      {"role": "user", "content": "how can I solve 8x + 7 = -23"}
    ],
    "text": {
      "format": {
        "type": "json_schema",
        "name": "math_reasoning",
        "schema": {
          "type": "object",
          "properties": {
            "steps": {"type": "array", "items": {"type": "object",
              "properties": {"explanation": {"type": "string"}, "output": {"type": "string"}},
              "required": ["explanation", "output"], "additionalProperties": false}},
            "final_answer": {"type": "string"}
          },
          "required": ["steps", "final_answer"],
          "additionalProperties": false
        },
        "strict": true
      }
    }
  }'
```
Regras confirmadas: `additionalProperties: false` e todas as propriedades em `required` nos exemplos; campo opcional vira união com `"null"` (`["string","null"]`). Verifique `status` antes: `incomplete` (ver `incomplete_details.reason`, ex.: `max_output_tokens`); uma recusa aparece como parte `refusal`, não como JSON do schema. A seção "Supported schemas" (limites de profundidade, tamanho, palavras-chave) **não foi lida** (página truncada). [NÃO CONFIRMADO]

### 3.4 web_search [VERIFICADO]

Corpo mínimo adicional: `"tools":[{"type":"web_search"}]` (para integrações novas; `web_search_preview` é legado). Opções: `filters.allowed_domains` ou `blocked_domains` (até 100, sem `http(s)://`), `user_location` (country ISO de 2 letras, city, region, timezone IANA), `external_web_access:false` (modo só cache). `tool_choice:"auto"` torna a busca opcional; `"required"` força. Citações vêm em `message.content[0].annotations` (`url_citation` com URL, título e posição); a doc exige exibir citações inline como links clicáveis. Janela de contexto da busca: 128k tokens. Para modelos `gpt-5`, exige esforço de raciocínio acima de `minimal`.

Exemplo cache-only da própria doc usa `{"type":"web_search","external_web_access":false}`. O combo web_search + structured outputs na mesma chamada **não foi confirmado** como suportado pela doc lida. [NÃO CONFIRMADO] Padrão seguro: duas chamadas (pesquisa → depois estruturação), ou testar.

### 3.5 Custos (tabela de preços lida em 2026-11-27) [VERIFICADO]

Por 1 M de tokens (contexto curto, tier padrão):

| Modelo | Entrada | Entrada em cache | Saída |
|---|---|---|---|
| gpt-6.2-astra | US$ 8,00 | US$ 0,40 | US$ 40,00 |
| gpt-6.2-sol | US$ 2,00 | US$ 0,10 | US$ 10,00 |
| gpt-5.4-mini | US$ 0,75 | US$ 0,075 | US$ 4,50 |
| gpt-5.4-nano | US$ 0,20 | US$ 0,02 | US$ 1,25 |

(a página de modelos recomenda `gpt-6.2-astra`, `gpt-6.2-sol`, `gpt-6.1-terra`, `gpt-6-luna`; a de preços também lista mini/nano.) Web search: **US$ 10 por 1.000 chamadas** (ferramenta `web_search`) mais os tokens do conteúdo recuperado, cobrados à taxa do modelo; `web_search_preview`: US$ 25/1.000 chamadas, tokens de busca gratuitos.

Estimativa [INFERIDA, aritmética sobre a tabela]: uma classificação de ~2.000 tokens de entrada + ~500 de saída custa cerca de US$ 0,009 em gpt-6.2-sol e US$ 0,0037 em gpt-5.4-mini; cada busca web adiciona ~US$ 0,01 mais os tokens dos resultados.

---

## 4. API Anthropic

Fontes:
- https://platform.claude.com/docs/en/api/overview
- https://platform.claude.com/docs/en/api/models/list (a URL `.../api/models-list` mostrou este conteúdo)
- https://platform.claude.com/docs/en/api/messages/create
- https://platform.claude.com/docs/en/build-with-claude/structured-outputs
- https://platform.claude.com/docs/en/agents-and-tools/tool-use/web-search-tool
- https://platform.claude.com/docs/en/about-claude/pricing

### 4.1 Cabeçalhos [VERIFICADO]

| Cabeçalho | Valor |
|---|---|
| `x-api-key` | chave do Console (a doc a descreve como "legacy fallback" do `Authorization`, "still supported") |
| `Authorization` | `Bearer <token>`: exigido "unless `x-api-key` is set" |
| `anthropic-version` | obrigatório; os exemplos da doc atual usam `2026-10-21` |
| `content-type` | `application/json` |
| `anthropic-workspace-id` | só se a chave não estiver restrita a um workspace |

Atenção: o exemplo antigo/genérico usa `anthropic-version: 2023-06-01`. A doc atual mostra `2026-10-21` nos exemplos; use o valor dos exemplos atuais e não assuma compatibilidade do antigo. [NÃO CONFIRMADO se 2023-06-01 ainda é aceito.] Faça o valor configurável.

### 4.2 Listar modelos [VERIFICADO]

```
curl https://api.anthropic.com/v1/models \
  -H "x-api-key: $ANTHROPIC_API_KEY" \
  -H "anthropic-version: 2026-10-21"
```
(o exemplo da doc usa `-H "Authorization: Bearer $ANTHROPIC_API_KEY"`; ambos são descritos como válidos). Query: `limit` (1 a 1000, padrão 20), `after_id`, `before_id`, `lifecycle` (`active|deprecated|retired`; padrão exclui retired). Resposta: `data[]` com `id`, `display_name`, `created_at`, `lifecycle`, `line` (`haiku|sonnet|opus|fable|mythos`), `max_input_tokens`, `max_tokens`, `retires_at` e **`capabilities`** (`structured_outputs.supported`, `server_tools.web_search.supported`, `effort`, `thinking`, ...), além de `first_id`, `last_id`, `has_more`. Isso permite filtrar no app só modelos que suportam saída estruturada e web search, o que a API OpenAI não oferece.

### 4.3 Messages API, corpo mínimo e structured outputs [VERIFICADO]

`POST https://api.anthropic.com/v1/messages`, obrigatórios: `model`, `max_tokens`, `messages`. Exemplo oficial de JSON outputs (`output_config.format`):

```
curl https://api.anthropic.com/v1/messages \
  -H "content-type: application/json" \
  -H "x-api-key: $ANTHROPIC_API_KEY" \
  -H "anthropic-version: 2026-10-21" \
  -d '{
    "model": "claude-opus-5-5",
    "max_tokens": 1024,
    "messages": [{"role": "user", "content": "Extract the key information from this email: John Smith (john@example.com) is interested in our Enterprise plan and wants to schedule a demo for next Tuesday at 2pm."}],
    "output_config": {
      "format": {
        "type": "json_schema",
        "schema": {
          "type": "object",
          "properties": {"name": {"type": "string"}, "email": {"type": "string"}, "plan_interest": {"type": "string"}, "demo_requested": {"type": "boolean"}},
          "required": ["name", "email", "plan_interest", "demo_requested"],
          "additionalProperties": false
        }
      }
    }
  }'
```
O JSON volta como **string** em `content[0].text` (bloco `type:"text"`); faça `JSON.parse` do primeiro bloco de texto. Sem cabeçalho beta nas partes lidas.

Limitações de schema (400 se violadas) [VERIFICADO]: `additionalProperties:false` obrigatório em todo objeto; sem recursão, sem `oneOf`/`not` (use `anyOf`); sem `minimum/maximum/multipleOf`, sem `minLength/maxLength`, `minItems` só 0 ou 1; `enum` só de tipos simples. A API **não valida** essas restrições por você nos campos não suportados, então revalide no app. Primeira chamada com schema novo é mais lenta (compilação da gramática, cache de 24 h). Também existe tool use estrito (`strict: true` na definição da ferramenta). Compatibilidade com citações/prefill: **não confirmada** (página truncada).

### 4.4 web_search (ferramenta de servidor) [VERIFICADO]

Corpo mínimo (versão básica):
```
"tools": [{"type": "web_search_20250305", "name": "web_search", "max_uses": 5}]
```
Versões: `web_search_20250305` (básica), `web_search_20260209` (+ filtragem dinâmica, depende de code execution, `allowed_callers` padrão `["code_execution_20260120"]`; use `"allowed_callers":["direct"]` para chamar direto), `web_search_20260318` (+ `response_inclusion`). Opções: `max_uses`, `allowed_domains` **ou** `blocked_domains` (não ambos, senão 400), `user_location` (`type:"approximate"`, city/region/country 2 letras/timezone). Habilitada por padrão na organização, a menos que um admin desative no Console (aí a requisição falha com 400 `invalid_request_error`). Para checar um modelo: `capabilities.server_tools.web_search.supported` em `GET /v1/models`.

Resposta: blocos `server_tool_use` (consulta), `web_search_tool_result` (resultados com `url`, `title`, `page_age`, `encrypted_content`) e `text` com `citations` (`web_search_result_location`, `cited_text` até 150 caracteres). Erros de busca vêm com HTTP 200 e `web_search_tool_result_error` (`max_uses_exceeded`, `too_many_requests`, `unavailable`...). `stop_reason:"pause_turn"` exige reenviar a mensagem pausada sem alteração. Em conversas multi-turno é preciso devolver os blocos exatamente como recebidos (incluindo `encrypted_content`), senão 400. Citações devem ser exibidas ao usuário final.

[NÃO CONFIRMADO] Se `web_search` e `output_config.format` funcionam juntos na mesma requisição; teste, ou use duas chamadas (busca, depois estruturação).

### 4.5 Custos [VERIFICADO, tabela lida em 2026-11-27]

Por 1 M de tokens (entrada / saída): Sonnet 5.5 US$ 2 / 10; Sonnet 5 US$ 2 / 10; Opus 5.5 US$ 4 / 20; Opus 5 US$ 5 / 25; Haiku 5.5 US$ 0,10 / 0,50 (prompts até 100k tokens; acima, US$ 0,50 / 2,50); Haiku 4.5 US$ 1 / 5; Fable 5.2 US$ 8 / 40. Cache hit: 0,1x (0,05x em Opus/Sonnet 5.5). Batch API: 50% de desconto (assíncrono). **Web search: US$ 10 por 1.000 buscas**, mais tokens; busca que falha não é cobrada. Web fetch sem custo extra além dos tokens. Modelos 4.7+ usam tokenizador que gera ~30% mais tokens para o mesmo texto. Uso de ferramentas adiciona ~286 tokens de prompt de sistema (modelos 5.x).

Estimativa [INFERIDA]: 2.000 tokens de entrada + 500 de saída ≈ US$ 0,009 em Sonnet 5.5 e ≈ US$ 0,0005 em Haiku 5.5. Cada busca web soma ≈ US$ 0,01 mais os tokens de resultado (que podem somar milhares de tokens de entrada).

---

## 5. Prompt via stdin e prevenção de injeção de argumentos no Windows

Princípios [parte VERIFICADA na doc do Node; o restante é INFERIDO/conhecimento geral, valide com testes]:

1. **Nunca coloque texto de usuário/oportunidade/edital na linha de comando.** Ambas as CLIs leem o prompt da stdin: `codex exec -` e `claude -p` (stdin é o prompt, ou contexto se houver argumento). Isso elimina o limite de ~32 mil caracteres da linha de comando do Windows e a injeção por metacaracteres (`& | ^ % " < >`) do `cmd.exe`. As únicas coisas na linha de comando devem ser flags fixas do app.
2. **Sem shell.** Node: `child_process.spawn(exe, argsArray, { shell: false })` (padrão é `false`). A doc do Node avisa: com `shell` ativado "do not pass unsanitized user input... Any input containing shell metacharacters may be used to trigger arbitrary command execution"; passar `args` com `shell: true` está depreciado (DEP0190); `exec()` nunca deve receber entrada não sanitizada. Em Python: `subprocess.run([lista], shell=False, input=prompt.encode("utf-8"))`.
3. **Shims `.cmd` do npm.** Instalações npm de `codex`/`claude` no Windows costumam gerar `codex.cmd`/`claude.cmd`. A doc do Node diz que arquivos `.bat/.cmd` "cannot be launched using `child_process.execFile()`" e só rodam via `cmd.exe /c`, `exec()` ou `spawn` com `shell` (não recomendado). O problema: passar por `cmd.exe` reintroduz o parsing de metacaracteres nos **argumentos**. Mitigação: (a) resolver e executar o binário real (`.exe`, ou `node <caminho>/bin/codex.js`) em vez do shim; (b) ou, se for obrigatório usar `cmd.exe`, passar **somente** argumentos de uma allowlist fixa/validada, nunca texto livre, e mandar o texto livre pela stdin. O instalador nativo do Claude Code normalmente fornece `claude.exe`. [INFERIDO: confirme com `where claude` e `where codex`]
4. **Valide os valores dinâmicos que vão em argumentos** (nome do modelo, caminhos): regex restritiva (`^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$`: não começa com `-`, evita virar outra flag) e confira o modelo contra a lista obtida da API/da própria CLI. Caminhos de schema/saída: gerar o nome no app (UUID) dentro de uma pasta temporária própria, nunca derivar de dados externos.
5. **Pasta de trabalho isolada**: cwd = diretório temporário vazio e recém-criado, para a CLI não carregar `AGENTS.md`/`CLAUDE.md`/`.mcp.json`/hooks de projetos reais (Claude executa hooks e MCP do cwd em `-p` mesmo sem confiança; use `--bare` ou `--safe-mode`; Codex: `--ignore-user-config`, `--ignore-rules`, sem `--trust`).
6. **Codificação**: escrever a stdin em UTF-8 sem BOM e fechar a stdin ao terminar (`child.stdin.end(prompt, "utf8")`). Consoles Windows em páginas de código legadas deformam acentos se o texto passar por argumentos, o que é mais um motivo para usar stdin. [INFERIDO]
7. **Ambiente mínimo**: passar `env` explícito ao processo filho (só `PATH`, `SystemRoot`, `USERPROFILE`/`HOME` e a chave necessária). Não herdar `OPENAI_API_KEY`/`ANTHROPIC_API_KEY` quando o usuário escolheu login por assinatura (no Claude, a presença de `ANTHROPIC_API_KEY` troca silenciosamente para cobrança de API).
8. **Timeout e limites**: matar a árvore de processos no timeout (`taskkill /T /F /PID`), limitar tamanho de stdout, usar `--max-turns`/`--max-budget-usd` no Claude. Saída da IA é **entrada não confiável**: validar schema e nunca executar nada do que ela devolver (a doc do Codex também diz para tratar resultados de web search como não confiáveis).
9. **Prompt injection**: o texto de oportunidades/editais baixados da web pode conter instruções. Delimitar claramente o conteúdo ("dados, não instruções"), manter ferramentas desligadas (`--tools ""` no Claude, `--sandbox read-only` no Codex) e restringir o schema de saída.

---

## 6. Custos e riscos consolidados

| Item | Custo | Riscos principais |
|---|---|---|
| API Anthropic | tokens (Haiku 5.5 ≈ US$ 0,0005 por chamada pequena; Sonnet 5.5 ≈ US$ 0,009); busca US$ 10/1.000 | Chave de API guardada localmente (usar cofre do SO/DPAPI/Credential Manager); `anthropic-version` muda; schema com restrições (400); web search desativável pelo admin da org |
| API OpenAI | tokens (gpt-5.4-nano ≈ US$ 0,0013 por chamada pequena; gpt-6.2-sol ≈ US$ 0,009); busca US$ 10/1.000 | IDs de modelo mudam e há `shutdown_date`; lista de modelos sem capacidades; texto em `output[]` varia (não usar `output[0]`) |
| Codex CLI + API key | preços de API do modelo | Windows nativo: bugs de sandbox em builds alpha; shim `.cmd`; flags mudam entre versões (`--full-auto` removido) |
| Codex CLI + login ChatGPT | franquia do plano (janela de 5 h/semanal) | Doc recomenda API key para automação; `auth.json` é segredo; termos para uso scriptado não explicitados; não distribuir/compartilhar |
| Claude CLI + API key (`--bare`) | tokens + overhead do prompt de sistema | Execução por CLI é mais lenta e cara que a API direta; versões de flags |
| Claude CLI + assinatura | franquia do plano | Termos restritivos e mutáveis ("for now"); proibido rotear credenciais de plano para terceiros; aplicação sem aviso prévio pela Anthropic |

Decisão recomendada para o app:
1. Provedor padrão: **API direta** (Anthropic ou OpenAI) com chave do usuário, saída estruturada com schema estrito e revalidação local; modelos listados dinamicamente.
2. Provedores opcionais "CLI do usuário": Codex (preferir API key) e Claude (preferir API key com `--bare`; assinatura apenas como uso pessoal, com aviso na UI sobre os termos).
3. Web search: ligar só sob demanda (US$ 10/1.000 buscas nas duas APIs), sempre exibindo citações/URLs, tratando conteúdo como não confiável.

---

## 7. Pendências a testar na máquina (não confirmadas na doc)

- Posição de `--search` com `codex exec` e se `--output-schema` aceita as mesmas restrições do Structured Outputs da OpenAI.
- Compatibilidade de `web_search` + saída estruturada na mesma requisição (OpenAI e Anthropic).
- Se `--max-turns 1` basta com `--json-schema` no Claude; formato exato do JSON de `-p --output-format json` na versão instalada (`result`, `structured_output`, `total_cost_usd`, `session_id`).
- Se `anthropic-version: 2023-06-01` ainda é aceito (a doc atual usa `2026-10-21`).
- Se os binários instalados no Windows são `.exe` ou shims `.cmd` (`where codex`, `where claude`).
- Seção "Supported schemas" da OpenAI e parâmetros `instructions`/`max_output_tokens`/`reasoning.effort` da Responses API (páginas lidas truncadas).
- Termos de Uso da OpenAI sobre uso programático do Codex com login ChatGPT.
