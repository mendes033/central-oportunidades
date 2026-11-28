using Opportunity.Core;
using Opportunity.Infrastructure;

namespace Opportunity.Api;

public sealed record StateRequest(string State);
public sealed record SecretRequest(string Name, string? Value);
public sealed record GeocodeRequest(string Query);

public static class Endpoints
{
    static readonly DateTimeOffset Started = DateTimeOffset.UtcNow;
    static readonly string[] AiProviders = ["none", "codex-cli", "claude-cli", "openai-api", "anthropic-api"];
    // "Reanalisar" roda a IA de forma síncrona: no máximo 2 ao mesmo tempo (usuário local; evita enxame de processos de CLI).
    static readonly SemaphoreSlim ReanalyzeSlots = new(2);

    public static void Map(WebApplication app, Database db, Store store, string dataDir)
    {
        var api = app.MapGroup("/api");
        // Reanálise automática é conveniência: falha aqui nunca pode desfazer nem mascarar a ação do usuário já gravada.
        void Requeue(Func<object?> queue)
        {
            try { queue(); }
            catch (Exception ex) { app.Logger.LogWarning("Falha ao enfileirar reanálise: {Tipo}: {Msg}", ex.GetType().Name, Redact.Secrets(ex.Message)); }
        }

        api.MapGet("/health", () => new { status = "ok", version = typeof(Endpoints).Assembly.GetName().Version?.ToString(3) ?? "0.1.0", dataDir, startedAt = Started });

        // ---------- perfis ----------
        api.MapGet("/profiles", () => store.ListProfiles());

        api.MapPost("/profiles", (ProfileDto body) =>
        {
            Check(Store.ValidateProfile(body));
            ValidateAi(body.Ai);
            var created = store.CreateProfile(body);
            return Results.Created($"/api/profiles/{created.Id}", created);
        });

        api.MapGet("/profiles/{id:long}", (long id) => Results.Ok(Need(store.GetProfile(id))));

        api.MapPut("/profiles/{id:long}", (long id, ProfileDto body) =>
        {
            Check(Store.ValidateProfile(body));
            ValidateAi(body.Ai);
            var updated = Need(store.UpdateProfile(id, body));
            Requeue(() => store.QueueReanalysisIfNeeded(id));
            return Results.Ok(updated);
        });

        api.MapDelete("/profiles/{id:long}", (long id) => store.DeleteProfile(id) ? Results.NoContent() : throw NotFound());

        api.MapPost("/profiles/{id:long}/run", (long id) =>
        {
            Need(store.GetProfile(id));
            var run = store.EnqueueRun(id, "manual");
            return run.AlreadyActive ? Results.Ok(new { run, alreadyActive = true }) : Results.Accepted($"/api/profiles/{id}/runs", new { run });
        });

        api.MapPost("/profiles/{id:long}/pause", (long id) => Results.Ok(Need(store.SetPaused(id, true))));
        api.MapPost("/profiles/{id:long}/resume", (long id) => Results.Ok(Need(store.SetPaused(id, false))));
        api.MapGet("/profiles/{id:long}/runs", (long id) => { Need(store.GetProfile(id)); return Results.Ok(store.ListRuns(id)); });

        // ---------- anúncios ----------
        api.MapGet("/profiles/{id:long}/listings", (long id, string? state, string? sort) =>
        {
            Need(store.GetProfile(id));
            if (state is not null && state is not ("new" or "favorite" or "discarded" or "purchased" or "all" or "irrelevant"))
                throw new ApiException(400, "estado_invalido", "Estado de filtro inválido.");
            var s = sort is "price" or "recent" ? sort : "rank";
            return Results.Ok(store.GetListings(id, state, s));
        });

        api.MapPut("/profiles/{id:long}/listings/{listingId:long}/state", (long id, long listingId, StateRequest body) =>
        {
            if (body?.State is not ("new" or "favorite" or "discarded" or "purchased"))
                throw new ApiException(400, "estado_invalido", "Estado inválido.");
            if (!store.SetState(id, listingId, body.State)) throw NotFound();
            Requeue(() => store.QueueReanalysisIfNeeded(id)); // descartar/restaurar muda os comparáveis dos outros anúncios
            return Results.Ok(Need(store.GetListing(id, listingId)));
        });

        api.MapPost("/profiles/{id:long}/listings/{listingId:long}/reanalyze", async (long id, long listingId, AnalysisService analysis, HttpContext ctx) =>
        {
            Need(store.GetListing(id, listingId));
            if (!await ReanalyzeSlots.WaitAsync(0))
                throw new ApiException(429, "analise_em_andamento", "Já há reanálises demais em andamento; aguarde e tente de novo.");
            try { await analysis.AnalyzeAsync(id, listingId, ctx.RequestAborted); } // pedido explícito: consulta a IA de novo
            finally { ReanalyzeSlots.Release(); }
            return Results.Ok(Need(store.GetListing(id, listingId)));
        });

        api.MapGet("/profiles/{id:long}/listings/{listingId:long}/analyses", (long id, long listingId) =>
        {
            Need(store.GetListing(id, listingId));
            return Results.Ok(store.ListAnalyses(id, listingId));
        });

        api.MapPost("/profiles/{id:long}/import", (long id, ImportRequest body) =>
        {
            Need(store.GetProfile(id));
            var input = Importer.ToInput(body);
            var up = store.UpsertListing(id, input);
            store.EnqueueRun(id, "import"); // a análise roda no agendador, uma por vez
            var listing = Need(store.GetListing(id, up.ListingId));
            return Results.Created($"/api/profiles/{id}/listings/{up.ListingId}", listing);
        });

        api.MapPost("/profiles/{id:long}/search-links", (long id) =>
        {
            var p = Need(store.GetProfile(id));
            var q = p.Params.Keywords.Count > 0 ? string.Join(' ', p.Params.Keywords) : p.Name;
            var links = p.Sources
                .Select(s => (s, info: SourceCatalog.Find(s), url: SourceCatalog.BuildSearchUrl(s, q)))
                .Where(x => x.url is not null)
                .Select(x => new { source = x.s, label = $"Buscar \"{Text.Clean(q, 60)}\" no {x.info!.Label}", url = x.url })
                .ToList();
            return Results.Ok(new { links });
        });

        // ---------- configurações ----------
        api.MapGet("/settings", () => store.GetSettings());

        api.MapPut("/settings", (SettingsDto body) =>
        {
            if (body is null || body.Ai is null || body.Travel is null || body.Search is null)
                throw new ApiException(400, "validacao", "Configurações incompletas.");
            ValidateAi(body.Ai, allowNone: true);
            if (body.Travel.ConsumptionKmPerL <= 0 || body.Travel.ConsumptionKmPerL > Travel.MaxConsumptionKmPerL)
                throw new ApiException(400, "consumo_invalido", $"Consumo deve ser maior que zero e no máximo {Travel.MaxConsumptionKmPerL:0} km/L.");
            if (body.Travel.FuelPricePerL < 0 || body.Travel.FuelPricePerL > Travel.MaxFuelPricePerL)
                throw new ApiException(400, "combustivel_invalido", $"Preço do combustível deve ficar entre 0 e R$ {Travel.MaxFuelPricePerL:0}.");
            if (body.Travel.Origin is { } o && (o.Label is null || o.Label.Length > 200 || !new GeoPoint(o.Lat, o.Lon).IsValid))
                throw new ApiException(400, "origem_invalida", "Origem inválida (rótulo até 200 caracteres e coordenadas válidas).");
            if (body.Search.Provider is not ("none" or "tavily")) throw new ApiException(400, "pesquisa_invalida", "Provedor de pesquisa inválido (use none ou tavily).");
            store.SaveSettings(body);
            Requeue(() => store.QueueReanalysisForAll()); // IA, deslocamento ou pesquisa mudaram: reanalisa perfis ativos
            return Results.Ok(store.GetSettings());
        });

        api.MapPut("/settings/secrets", (SecretRequest body, ISecretVault vault) =>
        {
            if (body?.Name is null || !SecretVault.AllowedNames.Contains(body.Name)) throw new ApiException(400, "segredo_invalido", "Nome de segredo inválido.");
            try { vault.Put(body.Name, body.Value); }
            catch (ArgumentException ex) { throw new ApiException(400, "segredo_invalido", ex.Message); }
            catch (PlatformNotSupportedException ex) { throw new ApiException(501, "plataforma", ex.Message); }
            Requeue(() => store.QueueReanalysisForAll()); // chave nova/removida muda o resultado das análises
            return Results.Ok(new { secrets = store.GetSettings().Secrets });
        });

        api.MapGet("/ai/providers", async (AiCatalog ai) => Results.Ok((await ai.ListAsync()).Select(p => new
        { id = p.Id, label = p.Label, available = p.Available, detail = p.Detail, models = p.Models, cost = p.Cost })));

        api.MapGet("/ai/models", async (string provider, AiCatalog ai, HttpContext ctx) =>
        {
            var (models, err) = await ai.ModelsAsync(provider, ctx.RequestAborted);
            if (err is not null && models.Count == 0) throw new ApiException(422, "modelos_indisponiveis", err);
            return Results.Ok(new { models });
        });

        api.MapPost("/geocode", async (GeocodeRequest body, IGeocoder geo, HttpContext ctx) =>
        {
            var r = await geo.SearchAsync(body?.Query ?? "", ctx.RequestAborted);
            return Results.Ok(new { results = r.Select(x => new { label = x.Label, lat = x.Lat, lon = x.Lon }) });
        });

        api.MapGet("/sources", () => SourceCatalog.All.Select(s => new
        { id = s.Id, label = s.Label, feasibility = s.Feasibility, mode = s.Mode, note = s.Note, searchUrlTemplate = s.SearchUrlTemplate }));

        api.MapPost("/maintenance/backup", () => Results.Ok(new { path = db.Backup(Path.Combine(dataDir, "backups")) }));

        api.MapFallback(() => Results.Json(new { error = new { code = "nao_encontrado", message = "Rota inexistente." } }, statusCode: 404));
    }

    static T Need<T>(T? v) where T : class => v ?? throw NotFound();
    static ApiException NotFound() => new(404, "nao_encontrado", "Recurso não encontrado.");
    static void Check(string? error) { if (error is not null) throw new ApiException(400, "validacao", error); }

    static void ValidateAi(AiSelectionDto ai, bool allowNone = false)
    {
        if (ai.Provider != "inherit" && !AiProviders.Contains(ai.Provider)) throw new ApiException(400, "ia_invalida", "Provedor de IA inválido.");
        if (!string.IsNullOrEmpty(ai.Model) && !ModelName.IsSafe(ai.Model)) throw new ApiException(400, "modelo_invalido", "Nome de modelo inválido.");
    }
}

public static class Importer
{
    // Fontes com domínio próprio: a URL colada precisa ser do domínio da fonte escolhida (evita link de terceiro rotulado como OLX/Facebook).
    static readonly Dictionary<string, string> SourceDomains = new() { ["olx"] = "olx.com.br", ["facebook-marketplace"] = "facebook.com" };

    public static ListingInput ToInput(ImportRequest b)
    {
        if (b is null) throw new ApiException(400, "validacao", "Corpo inválido.");
        var title = Text.Line(b.Title, 300);
        if (title.Length == 0) throw new ApiException(400, "titulo_obrigatorio", "Informe o título do anúncio.");
        if (b.Price is < 0 or > 100_000_000m) throw new ApiException(400, "preco_invalido", "Preço inválido.");
        var source = b.Source ?? "manual";
        if (SourceCatalog.Find(source) is null) throw new ApiException(400, "fonte_invalida", "Fonte desconhecida.");
        string? url = null;
        if (!string.IsNullOrWhiteSpace(b.Url))
        {
            if (!SafeUrl.TryHttp(b.Url, out var u)) throw new ApiException(400, "url_invalida", "URL deve ser http(s) válida, sem credenciais.");
            if (SourceDomains.TryGetValue(source, out var domain) && !(u.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)))
                throw new ApiException(400, "url_fonte_divergente", $"A URL não pertence a {domain}; escolha a fonte \"manual\" para outros sites.");
            url = u.AbsoluteUri; // forma escapada: ToString() poderia desfazer escapes
        }
        var sid = SourceIds.FromUrl(source, url);
        if (sid.Length == 0) sid = SourceIds.FromText(title, b.Location);
        // Preço zero não é preço conhecido ("a combinar", doação): guarda como ausente.
        return new ListingInput(source, sid, url, title, b.Price is 0 ? null : b.Price, b.Location is null ? null : Text.Line(b.Location, 200),
            // Texto colado nunca começa com os marcadores de resultado indexado (senão a busca poderia sobrescrever a importação manual).
            b.Description is null ? null : IndexedListing.NeutralizeForManual(Text.Clean(b.Description, 8000)), [], null);
    }
}
