using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Opportunity.Core;

namespace Opportunity.Infrastructure;

/// <summary>
/// Análise em camadas: (1) IA extrai fatos (dados não confiáveis → JSON validado); (2) pesquisa de referências por regex;
/// (3) deslocamento; (4) cálculo determinístico de orçamento e ranking (Core). Falha de qualquer camada => uso parcial explícito.
/// </summary>
public sealed class AnalysisService
{
    public static IReadOnlyList<UpgradeEstimate> UpgradesForRanking(IReadOnlyList<UpgradeEstimate>? upgrades,
        IReadOnlyList<Requirement>? requirements = null)
    {
        if (upgrades is null || (upgrades.Count == 0 && requirements?.Any(r => r.Status != RequirementStatus.Met) == true))
            return [new UpgradeEstimate("melhorias não avaliadas", null, CostKind.Unknown, "Não há dados suficientes para concluir que nenhuma melhoria é necessária.")];
        return upgrades.Select(u => u with { Value = null, Kind = CostKind.Unknown,
            Note = "Preço sem referência verificável; consulte antes de comprar." }).ToList();
    }

    public static UpgradeEstimate EstimateUpgrade(UpgradeEstimate upgrade, IReadOnlyList<ReferencePrice> refs)
    {
        var groups = refs.Where(r => r.Price > 0 && r.Condition != ItemCondition.Unknown
                && SafeUrl.TryHttp(r.Url, out _)
                && ReferenceMatching.MatchesUpgrade(upgrade.Name, r.Title))
            .GroupBy(r => r.Condition)
            .Select(g => new { Condition = g.Key, Items = g.GroupBy(r => r.Source, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList() })
            .Where(g => g.Items.Count >= 2)
            .Select(g => new { g.Condition, Price = Ranking.Median(g.Items.Select(x => x.Price).ToList()), Count = g.Items.Count })
            .OrderBy(g => g.Price).ToList();
        if (groups.Count == 0)
            return upgrade with { Value = null, Kind = CostKind.Unknown, Note = "Sem duas referências comparáveis; preço desconhecido." };
        var best = groups[0];
        var kind = best.Condition == ItemCondition.Used ? "usado" : "novo";
        return upgrade with { Value = best.Price, Kind = CostKind.Estimated,
            Note = $"Mediana de {best.Count} referências para item {kind}; confirme preço, disponibilidade e compatibilidade." };
    }

    public static decimal? SuggestedMaxPrice(RankingResult result)
    {
        if (result.Comparable is not { Count: >= 2 } comparable ||
            result.Costs.Budget is not { } budget ||
            result.Costs.Upgrades.Value is not { } upgrades ||
            result.Costs.Travel.Cost.Value is not { } travel ||
            result.Costs.Total.UnknownParts.Any(p => !string.Equals(p, "pedágios", StringComparison.OrdinalIgnoreCase)))
            return null;
        return Math.Max(0, Math.Min(comparable.Median, budget.Limit - upgrades - travel));
    }

    public const int MaxExtraRequirements = 10;

    public static List<Requirement> MergeRequirements(IReadOnlyList<string> wanted, IReadOnlyList<Requirement> extracted)
    {
        var result = wanted.Select(w => extracted.FirstOrDefault(r => string.Equals(r.Text, w, StringComparison.OrdinalIgnoreCase))
            ?? new Requirement(w, RequirementStatus.Unknown, "Não avaliado.")).ToList();
        // Requisitos além dos do perfil (a IA os extrai da descrição do comprador) são limitados: um anúncio com texto
        // malicioso não pode inflar a nota fabricando dezenas de requisitos "atendidos".
        result.AddRange(extracted.Where(r => result.All(x => !string.Equals(x.Text, r.Text, StringComparison.OrdinalIgnoreCase))).Take(MaxExtraRequirements));
        return result;
    }
    readonly Store _store; readonly AiCatalog _ai; readonly IReferenceSearch _search; readonly TravelService _travel;
    readonly ILogger<AnalysisService> _log;
    readonly Func<string, IAiProvider?>? _providerOverride;

    public AnalysisService(Store store, AiCatalog ai, IReferenceSearch search, TravelService travel, ILogger<AnalysisService> log,
        Func<string, IAiProvider?>? providerOverride = null)
    {
        _store = store; _ai = ai; _search = search; _travel = travel; _log = log; _providerOverride = providerOverride;
    }

    // Reanálises (perfil/comparáveis mudaram) repetem as mesmas consultas: reaproveita buscas sem erro por 6 h (inclusive "sem resultados").
    // O cache é descartado quando o provedor ou a chave de pesquisa mudam (Store.SearchStamp). Erros nunca são guardados.
    // ponytail: cache só em memória e sem LRU (limitado a 200 consultas); perde-se ao reiniciar.
    static readonly TimeSpan SearchTtl = TimeSpan.FromHours(6);
    readonly Dictionary<string, (DateTimeOffset At, List<ReferencePrice> Refs)> _searchCache = new(StringComparer.OrdinalIgnoreCase);
    string _searchCacheStamp = "";

    async Task<(List<ReferencePrice> Refs, string? Error)> SearchCachedAsync(string query, CancellationToken ct)
    {
        var stamp = _store.SearchStamp();
        lock (_searchCache)
        {
            if (stamp != _searchCacheStamp) { _searchCache.Clear(); _searchCacheStamp = stamp; }
            if (_searchCache.TryGetValue(query, out var hit) && DateTimeOffset.UtcNow - hit.At < SearchTtl)
                return (hit.Refs.ToList(), null);
        }
        var result = await _search.FindAsync(query, ct);
        if (result.Error is null)
            lock (_searchCache)
            {
                // Se a configuração mudou durante a consulta, o resultado pode ser do provedor antigo: não guarda.
                if (stamp == _searchCacheStamp)
                {
                    if (_searchCache.Count >= 200) _searchCache.Clear();
                    _searchCache[query] = (DateTimeOffset.UtcNow, result.Refs.ToList());
                }
            }
        return result;
    }

    /// <summary>Chave dos dados que determinam os fatos da IA: versão do anúncio, textos do perfil usados no prompt e a IA escolhida.</summary>
    static string FactsKey(ProfileDto p, long versionId, AiSelectionDto sel) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', "prompt-v1", versionId, p.Description,
            string.Join('\u001e', p.Params.MustHave), string.Join('\u001e', p.Params.NiceToHave), sel.Provider, sel.Model ?? ""))));

    /// <summary>
    /// Analisa um anúncio. Busca, comparáveis, orçamento e deslocamento são SEMPRE recalculados (a busca usa o cache de 6 h).
    /// A IA é refeita, exceto com <paramref name="reuseAiFacts"/> (reanálise automática): então os fatos da análise anterior
    /// (requisitos, melhorias, incertezas) são reaproveitados se a versão do anúncio, os textos do perfil usados no prompt e a IA
    /// escolhida não mudaram. "Reanalisar" pedido pelo usuário usa false e consulta a IA de novo.
    /// </summary>
    public async Task<AnalysisDto?> AnalyzeAsync(long profileId, long listingId, CancellationToken ct, bool reuseAiFacts = false)
    {
        var inputsAt = DateTimeOffset.UtcNow; // tudo lido daqui em diante; mudanças posteriores invalidam esta análise
        var profile = _store.GetProfile(profileId);
        var lv = _store.LatestVersion(profileId, listingId);
        if (profile is null || lv is null) return null;
        var (versionId, listing) = lv.Value;
        var settings = _store.GetSettings();

        var warnings = new List<string>();
        var uncertainties = new List<string>();

        // 1) IA
        var sel = profile.Ai.Provider == "inherit" || string.IsNullOrEmpty(profile.Ai.Provider) ? settings.Ai : profile.Ai;
        AiFacts facts = new("", [], [], []);
        bool factsAvailable = false;
        string providerUsed = "none";
        string? modelUsed = null;
        var factsKey = FactsKey(profile, versionId, sel);
        if (sel.Provider == "none" || string.IsNullOrEmpty(sel.Provider))
            uncertainties.Add("Nenhum provedor de IA configurado: requisitos e melhorias não foram avaliados.");
        else
        {
            if (reuseAiFacts && _store.LatestFacts(profileId, listingId) is { } prev && prev.Key == factsKey)
            {
                facts = prev.Facts; factsAvailable = true; providerUsed = sel.Provider; modelUsed = sel.Model;
            }
            else
            {
                var provider = _providerOverride?.Invoke(sel.Provider) ?? _ai.Create(sel.Provider);
                if (provider is null) warnings.Add($"Provedor de IA desconhecido: {sel.Provider}.");
                else
                {
                    var boundary = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
                    var res = await provider.CompleteAsync(new AiRequest(Prompts.SystemPrompt, Prompts.BuildUser(profile, listing, boundary), sel.Model), ct);
                    providerUsed = sel.Provider; modelUsed = sel.Model;
                    if (res.Error is not null) warnings.Add(Text.Clean($"IA ({sel.Provider}{(sel.Model is null ? "" : "/" + sel.Model)}) falhou: {Redact.Secrets(res.Error)}", 500));
                    else if (AiOutput.TryParse(res.Json, out var parsed, out var perr)) { facts = parsed; factsAvailable = true; }
                    else warnings.Add("Resposta da IA descartada: " + perr);
                }
            }
        }

        // Requisitos: sempre cobre os do perfil; o que a IA não avaliou fica "desconhecido".
        var wanted = profile.Params.MustHave.Concat(profile.Params.NiceToHave).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var reqs = MergeRequirements(wanted, facts.Requirements);
        uncertainties.AddRange(facts.Uncertainties);

        // 2) Referências (falha não derruba a análise)
        var query = string.Join(' ', profile.Params.Keywords.Take(4).Append(listing.Title)).Trim();
        var (foundRefs, refErr) = await SearchCachedAsync(query, ct);
        if (refErr is not null) warnings.Add(Text.Clean(Redact.Secrets(refErr), 300));

        // Só comparamos anúncios com a mesma identificação específica e condição explícita.
        var listingCondition = PriceParser.Condition(listing.Title + " " + listing.Description);
        var refs = foundRefs.Where(r => ReferenceMatching.Matches(listing.Title, listingCondition, r.Title, r.Condition)
            && !string.Equals(r.Url, listing.Url, StringComparison.OrdinalIgnoreCase)).ToList();
        var excludedCount = foundRefs.Count - refs.Count;
        foreach (var other in _store.GetListings(profileId, "all", "recent"))
        {
            var otherCondition = PriceParser.Condition(other.Title + " " + other.Description);
            if (other.Id == listing.Id || other.State == "discarded" || other.Price is not > 0
                || !SafeUrl.TryHttp(other.Url, out var uri)
                || !ReferenceMatching.Matches(listing.Title, listingCondition, other.Title, otherCondition))
            {
                continue;
            }
            if (refs.Any(r => string.Equals(r.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))) continue;
            refs.Add(new ReferencePrice(other.Title, uri.AbsoluteUri, other.Price.Value, otherCondition,
                other.CollectedAt, other.Source, "Outro anúncio importado neste perfil; confirme os detalhes."));
        }
        if (excludedCount > 0)
            uncertainties.Add("Resultados de pesquisa sem correspondência específica foram excluídos da comparação.");

        var upgradeCosts = UpgradesForRanking(factsAvailable ? facts.Upgrades : null, reqs).ToList();
        var upgradeRefs = new List<ReferencePrice>();
        if (factsAvailable && settings.Search.Provider != "none")
        {
            for (var i = 0; i < Math.Min(upgradeCosts.Count, 3); i++)
            {
                if (upgradeCosts[i].Name == "melhorias não avaliadas") continue;
                var (candidates, error) = await SearchCachedAsync(upgradeCosts[i].Name, ct);
                if (error is not null)
                {
                    warnings.Add(Text.Clean($"Pesquisa de melhoria {upgradeCosts[i].Name}: {Redact.Secrets(error)}", 300));
                    continue;
                }
                var relevant = candidates.Where(r => r.Condition != ItemCondition.Unknown &&
                    ReferenceMatching.MatchesUpgrade(upgradeCosts[i].Name, r.Title)).ToList();
                upgradeCosts[i] = EstimateUpgrade(upgradeCosts[i], relevant);
                upgradeRefs.AddRange(relevant);
            }
            if (upgradeCosts.Count > 3)
                uncertainties.Add("A pesquisa automática de melhorias foi limitada às três primeiras.");
        }

        // 3) Deslocamento
        var travel = await _travel.ComputeAsync(profile.Origin ?? settings.Travel.Origin, listing.Location, settings.Travel, ct);

        // 4) Ranking determinístico
        var cond = listingCondition;
        var input = new RankingInput(listing.Price, profile.BudgetTotal, cond, reqs, upgradeCosts, travel, refs, uncertainties);
        var rr = Ranking.Compute(input);
        warnings.AddRange(rr.Warnings);

        var dto = new AnalysisDto
        {
            Provider = providerUsed,
            Model = modelUsed,
            CreatedAt = DateTimeOffset.UtcNow,
            Score = rr.Score,
            Confidence = rr.Confidence.ToString().ToLowerInvariant(),
            Summary = facts.Summary,
            Requirements = reqs,
            Costs = new CostsDto(rr.Costs.Listing, rr.Costs.Upgrades,
                new TravelDto(rr.Costs.Travel.Cost.Value, rr.Costs.Travel.Cost.Kind, rr.Costs.Travel.DistanceKm, rr.Costs.Travel.DurationMin,
                    rr.Costs.Travel.Method, rr.Costs.Travel.TollsKnown, rr.Costs.Travel.Note),
                rr.Costs.Total, rr.Costs.Budget),
            References = refs.Concat(upgradeRefs).DistinctBy(r => r.Url).ToList(),
            ComparablePrice = rr.Comparable,
            SuggestedMaxPrice = SuggestedMaxPrice(rr),
            Uncertainties = rr.Uncertainties.ToList(),
            Components = rr.Components.ToList(),
            Warnings = warnings.Distinct().ToList(),
        };
        var id = _store.SaveAnalysis(profileId, listingId, versionId, dto, inputsAt, factsAvailable ? (factsKey, facts) : null);
        _log.LogInformation("Análise salva: perfil {Profile} anúncio {Listing} score {Score}", profileId, listingId, dto.Score);
        return dto with { Id = id };
    }
}

public sealed class RunService
{
    readonly Store _store; readonly AnalysisService _analysis; readonly ILogger<RunService> _log;
    readonly IListingSearch? _listingSearch;
    public RunService(Store store, AnalysisService analysis, ILogger<RunService> log, IListingSearch? listingSearch = null)
    {
        _store = store; _analysis = analysis; _log = log; _listingSearch = listingSearch;
    }

    public async Task ExecuteAsync(RunRow run, CancellationToken ct)
    {
        var sources = new List<SourceStatusDto>();
        int ok = 0, failed = 0, aiFailed = 0;
        try
        {
            var profile = _store.GetProfile(run.ProfileId);
            if (profile is null) { _store.CompleteRun(run.Id, "failed", "Perfil removido.", sources); return; }

            foreach (var s in profile.Sources)
            {
                if (s == "manual") sources.Add(new(s, "ok", "Importação manual: novos anúncios entram quando você os importa."));
                else if (SourceCatalog.Find(s) is { } info)
                {
                    if (run.Kind is "import" or "reanalysis")
                    {
                        sources.Add(new(s, "skipped", $"{info.Label}: execução apenas para análise; não pesquisou novos anúncios."));
                    }
                    else if (_listingSearch is null)
                    {
                        sources.Add(new(s, "unavailable", $"{info.Label}: pesquisa indexada indisponível."));
                    }
                    else
                    {
                        try
                        {
                            var found = await _listingSearch.FindAsync(s, profile, ct);
                            if (found.Error is not null)
                            {
                                sources.Add(new(s, "error", $"{info.Label}: {found.Error}"));
                            }
                            else
                            {
                                foreach (var candidate in found.Listings) _store.UpsertListing(profile.Id, candidate, preserveExisting: true);
                                sources.Add(new(s, "ok", $"{info.Label}: {found.Listings.Count} anúncio(s) indexado(s) encontrado(s). Cobertura parcial; confirme disponibilidade, preço e localização no original."));
                            }
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception ex)
                        {
                            _log.LogWarning(ex, "Falha na busca indexada de {Source}", s);
                            sources.Add(new(s, "error", $"{info.Label}: falha na pesquisa indexada."));
                        }
                    }
                }
                else sources.Add(new(s, "unavailable", "Fonte desconhecida."));
            }

            foreach (var listingId in _store.ListingsNeedingAnalysis(run.ProfileId))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var result = await _analysis.AnalyzeAsync(run.ProfileId, listingId, ct, reuseAiFacts: true);
                    if (result is null)
                    {
                        failed++;
                        continue;
                    }
                    ok++;
                    if (result.Warnings.Any(w => w.StartsWith("IA (", StringComparison.Ordinal) ||
                        w.StartsWith("Resposta da IA descartada:", StringComparison.Ordinal) ||
                        w.StartsWith("Provedor de IA desconhecido:", StringComparison.Ordinal)))
                        aiFailed++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { failed++; _log.LogWarning(ex, "Falha ao analisar anúncio {Listing}", listingId); }
            }
            bool partial = failed > 0 || aiFailed > 0 || sources.Any(s => s.Status is "error" or "unavailable");
            var summary = $"{ok} resultado(s) salvo(s)" +
                (aiFailed > 0 ? $", {aiFailed} com análise parcial por falha de IA" : "") +
                (failed > 0 ? $", {failed} com falha ao analisar" : "") + ".";
            _store.CompleteRun(run.Id, partial ? "partial" : "succeeded", summary, sources);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _store.CompleteRun(run.Id, "interrupted", "Cancelada ao encerrar o serviço.", sources);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Execução {Run} falhou", run.Id);
            _store.CompleteRun(run.Id, "failed", "Erro inesperado.", sources, Text.Clean(Redact.Secrets(ex.Message), 300));
        }
    }
}

/// <summary>Agendador persistente: estado vive no SQLite; reinício recupera execuções órfãs sem repetir buscas perdidas.</summary>
public sealed class SchedulerService : BackgroundService
{
    readonly Store _store; readonly RunService _runs; readonly ILogger<SchedulerService> _log;
    public SchedulerService(Store store, RunService runs, ILogger<SchedulerService> log) { _store = store; _runs = runs; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { int n = _store.RecoverAfterRestart(); if (n > 0) _log.LogInformation("{N} execução(ões) pendente(s) criada(s) após reinício", n); }
        catch (Exception ex) { _log.LogError(ex, "Falha na recuperação inicial"); }

        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (_store.GetSettings().SchedulerEnabled) _store.EnqueueDue();
                var next = _store.ClaimNextPending();
                if (next is not null) { await _runs.ExecuteAsync(next, stop); continue; }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _log.LogError(ex, "Erro no ciclo do agendador"); }
            try { await Task.Delay(TimeSpan.FromSeconds(10), stop); } catch (OperationCanceledException) { break; }
        }
    }
}
