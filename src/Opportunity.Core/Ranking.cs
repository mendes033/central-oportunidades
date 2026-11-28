namespace Opportunity.Core;

/// <summary>
/// Cálculo determinístico e reproduzível: mesma entrada => mesma saída.
/// Pesos: requisitos 40, preço vs. comparáveis 25, orçamento 20, deslocamento 15.
/// Componentes sem dado real recebem pontuação neutra, marcada HasData=false, e reduzem a confiança.
/// </summary>
public static class Ranking
{
    public const double WRequirements = 40, WPrice = 25, WBudget = 20, WTravel = 15;

    public static RankingResult Compute(RankingInput input)
    {
        var warnings = new List<string>();
        var uncertainties = new List<string>(input.Uncertainties);

        var comparable = ComputeComparable(input);
        var suspicion = PriceSanity.Check(input.ListingPrice, comparable);
        if (suspicion is not null) uncertainties.Add(suspicion);
        var costs = BuildCosts(input, uncertainties, warnings, suspicion);

        var components = new List<ScoreComponent>
        {
            RequirementsComponent(input, uncertainties),
            PriceComponent(input, comparable, uncertainties, suspicion is not null),
            BudgetComponent(input, costs, warnings, suspicion is not null),
            TravelComponent(costs, uncertainties),
        };

        var withData = components.Where(c => c.HasData).ToList();
        double? score = withData.Count >= 2 ? Math.Round(components.Sum(c => c.Points), 1) : null;
        if (score is null)
            warnings.Add("Dados insuficientes para uma pontuação confiável; o anúncio aparece sem nota.");

        double coverage = withData.Sum(c => c.Max) / (WRequirements + WPrice + WBudget + WTravel);
        var confidence = coverage >= 0.8 ? Confidence.High : coverage >= 0.5 ? Confidence.Medium : Confidence.Low;
        if (comparable is { Count: < 3 } && confidence == Confidence.High) confidence = Confidence.Medium;
        if (input.ListingPrice is not > 0 || suspicion is not null || costs.Upgrades.Kind == CostKind.Unknown ||
            costs.Total.UnknownParts.Any(p => p.StartsWith("melhoria:", StringComparison.OrdinalIgnoreCase)))
            confidence = Confidence.Low;
        else if (input.ListingPriceUnconfirmed && confidence == Confidence.High)
            confidence = Confidence.Medium; // preço indexado não confirmado: nunca confiança alta

        return new RankingResult(score, confidence, costs, comparable, components,
            uncertainties.Distinct().ToList(), warnings.Distinct().ToList());
    }

    /// <param name="priceSuspicion">Motivo de <see cref="PriceSanity.Check"/>: o preço anunciado vira estimativa (nunca fato) e entra como parte incerta.</param>
    public static CostBreakdown BuildCosts(RankingInput input, List<string> uncertainties, List<string> warnings, string? priceSuspicion = null)
    {
        // Preço zero ou negativo não é preço conhecido (anúncio "a combinar", fictício ou erro de digitação).
        var listing = input.ListingPrice is { } p && p > 0
            ? (priceSuspicion is null && !input.ListingPriceUnconfirmed ? Money.Known(p) : Money.Estimated(p))
            : Money.Unknown;
        if (listing.Value is null) uncertainties.Add("Preço do anúncio ausente, zero ou inválido.");
        else if (input.ListingPriceUnconfirmed)
            uncertainties.Add("Preço encontrado em busca indexada: confirme no anúncio; os custos calculados a partir dele são estimados.");

        var unknownParts = new List<string>();
        if (priceSuspicion is not null) unknownParts.Add("preço do anúncio (suspeito)");
        decimal upgradeSum = 0;
        int knownUpgrades = 0;
        var upgradeKind = CostKind.Known;
        foreach (var u in input.Upgrades)
        {
            if (u.Value is null || u.Value < 0 || u.Kind == CostKind.Unknown)
            {
                unknownParts.Add($"melhoria: {u.Name}");
                upgradeKind = CostKind.Estimated;
                continue;
            }
            upgradeSum += u.Value.Value;
            knownUpgrades++;
            if (u.Kind == CostKind.Estimated) upgradeKind = CostKind.Estimated;
        }
        UpgradeCosts upgrades = input.Upgrades.Count == 0
            ? new UpgradeCosts(0m, CostKind.Known, input.Upgrades)
            : knownUpgrades == 0
                ? new UpgradeCosts(null, CostKind.Unknown, input.Upgrades)
                : new UpgradeCosts(Math.Round(upgradeSum, 2), upgradeKind, input.Upgrades);

        var travel = input.Travel;
        if (travel.Cost.Value is null) unknownParts.Add("deslocamento");
        if (!travel.TollsKnown) unknownParts.Add("pedágios");
        if (travel.Method == TravelMethod.StraightLine)
            warnings.Add("Deslocamento calculado em linha reta: aproximação que pode subestimar a viagem real.");

        decimal sum = (listing.Value ?? 0) + (upgrades.Value ?? 0) + (travel.Cost.Value ?? 0);
        CostKind totalKind;
        if (listing.Value is null) totalKind = CostKind.Unknown;
        else if (unknownParts.Count == 0 && upgrades.Kind == CostKind.Known && travel.Cost.Kind == CostKind.Known && listing.Kind == CostKind.Known)
            totalKind = CostKind.Known;
        else totalKind = CostKind.Estimated;

        var total = new TotalCost(totalKind == CostKind.Unknown ? null : Math.Round(sum, 2), totalKind, unknownParts);

        BudgetStatus? budget = null;
        if (input.BudgetTotal is { } limit && limit > 0)
        {
            if (total.Value is { } t)
            {
                var excess = Math.Max(0, t - limit);
                budget = new BudgetStatus(limit, Math.Max(0, limit - t), excess);
                if (excess > 0)
                    warnings.Add(unknownParts.Count > 0
                        ? $"Custo conhecido já excede o orçamento em R$ {excess:N2}; custos desconhecidos podem aumentar o excesso."
                        : $"Custo total excede o orçamento em R$ {excess:N2}.");
            }
            else budget = new BudgetStatus(limit, null, 0);
        }
        return new CostBreakdown(listing, upgrades, travel, total, budget);
    }

    public static ComparablePrice? ComputeComparable(RankingInput input)
    {
        if (input.ListingPrice is not { } price || price <= 0) return null;
        var refs = input.References.Where(r => r.Price > 0).ToList();
        if (input.ProfileCondition != ItemCondition.Unknown)
        {
            refs = refs.Where(r => r.Condition == input.ProfileCondition).ToList();
        }
        else if (refs.Select(r => r.Condition).Distinct().Count() > 1)
            return null; // Sem estado conhecido não é possível combinar preços de novo e usado.
        if (refs.Count == 0) return null;
        var median = Median(refs.Select(r => r.Price).ToList());
        var delta = (double)((price - median) / median) * 100.0;
        return new ComparablePrice(Math.Round(median, 2), refs.Count, Math.Round(delta, 1));
    }

    public static decimal Median(List<decimal> v)
    {
        v.Sort();
        int n = v.Count;
        return n % 2 == 1 ? v[n / 2] : (v[n / 2 - 1] + v[n / 2]) / 2m;
    }

    static ScoreComponent RequirementsComponent(RankingInput input, List<string> uncertainties)
    {
        var reqs = input.Requirements;
        if (reqs.Count == 0)
            return new("requirements", "Requisitos", WRequirements / 2, WRequirements,
                "Perfil sem requisitos avaliáveis; pontuação neutra.", false);
        double sum = 0;
        int known = 0;
        foreach (var r in reqs)
        {
            switch (r.Status)
            {
                case RequirementStatus.Met: sum += 1; known++; break;
                case RequirementStatus.Unknown: sum += 0.4; break;
                default: known++; break;
            }
        }
        int unknown = reqs.Count(r => r.Status == RequirementStatus.Unknown);
        if (unknown > 0) uncertainties.Add($"{unknown} requisito(s) não puderam ser confirmados pelo anúncio.");
        int met = reqs.Count(r => r.Status == RequirementStatus.Met);
        int unmet = reqs.Count(r => r.Status == RequirementStatus.Unmet);
        double pts = WRequirements * sum / reqs.Count;
        // Dado real somente se pelo menos metade dos requisitos foi verificada.
        bool hasData = known * 2 >= reqs.Count;
        return new("requirements", "Requisitos", Math.Round(pts, 1), WRequirements,
            $"{met} atendido(s), {unmet} não atendido(s), {unknown} desconhecido(s). Requisito não atendido não elimina o anúncio.", hasData);
    }

    static ScoreComponent PriceComponent(RankingInput input, ComparablePrice? cmp, List<string> uncertainties, bool suspicious)
    {
        if (suspicious)
            return new("price", "Preço vs. comparáveis", WPrice / 2, WPrice, "Preço anunciado suspeito; não pontuado.", false);
        if (cmp is null)
        {
            uncertainties.Add("Sem preços de referência comparáveis; o componente de preço é neutro.");
            return new("price", "Preço vs. comparáveis", WPrice / 2, WPrice, "Sem referências; pontuação neutra.", false);
        }
        double frac = Math.Clamp(0.5 - cmp.DeltaPct / 100.0 * 2.5, 0, 1);
        if (cmp.Count < 3) uncertainties.Add($"Apenas {cmp.Count} referência(s) de preço; comparação frágil.");
        string dir = cmp.DeltaPct < 0 ? "abaixo" : "acima";
        return new("price", "Preço vs. comparáveis", Math.Round(WPrice * frac, 1), WPrice,
            $"{Math.Abs(cmp.DeltaPct):0.#}% {dir} da mediana de R$ {cmp.Median:N2} ({cmp.Count} ref.).", cmp.Count >= 2);
    }

    static ScoreComponent BudgetComponent(RankingInput input, CostBreakdown costs, List<string> warnings, bool suspicious)
    {
        if (suspicious)
            return new("budget", "Orçamento", WBudget / 2, WBudget, "Preço anunciado suspeito; orçamento não pontuado.", false);
        if (costs.Budget is null)
            return new("budget", "Orçamento", WBudget / 2, WBudget,
                input.BudgetTotal is > 0 ? "Custo total desconhecido; pontuação neutra." : "Perfil sem orçamento; pontuação neutra.", false);
        var b = costs.Budget;
        double frac;
        if (b.Remaining is null) return new("budget", "Orçamento", WBudget / 2, WBudget, "Custo total desconhecido; pontuação neutra.", false);
        if (b.Excess > 0) frac = 0.5 * (1 - Math.Min(1.0, (double)(b.Excess / b.Limit) * 2));
        else frac = 0.5 + 0.5 * (double)(b.Remaining.Value / b.Limit);
        var note = b.Excess > 0 ? $"Excede em R$ {b.Excess:N2} (mínimo, se houver custo desconhecido)." : $"Sobra de R$ {b.Remaining:N2} (máximo, se houver custo desconhecido).";
        return new("budget", "Orçamento", Math.Round(WBudget * frac, 1), WBudget, note, true);
    }

    static ScoreComponent TravelComponent(CostBreakdown costs, List<string> uncertainties)
    {
        var t = costs.Travel;
        if (t.Cost.Value is null)
        {
            uncertainties.Add("Custo de deslocamento desconhecido.");
            return new("travel", "Deslocamento", WTravel / 2, WTravel, t.Note ?? "Sem origem/consumo/combustível; pontuação neutra.", false);
        }
        decimal basis = (costs.Listing.Value ?? 0) + (costs.Upgrades.Value ?? 0) + t.Cost.Value.Value;
        double share = basis > 0 ? (double)(t.Cost.Value.Value / basis) : 0;
        double frac = 1 - Math.Min(1.0, share * 10);
        var method = t.Method == TravelMethod.StraightLine ? " (linha reta, aproximado)" : "";
        return new("travel", "Deslocamento", Math.Round(WTravel * frac, 1), WTravel,
            $"R$ {t.Cost.Value:N2}{method}; pedágios {(t.TollsKnown ? "incluídos" : "desconhecidos")}.", true);
    }
}

/// <summary>Sinaliza preços anunciados que parecem fictícios ou fora da realidade (nunca eliminam o anúncio).</summary>
public static class PriceSanity
{
    /// <summary>Motivo em pt-BR ou null. Ausente/zero é tratado em <see cref="Ranking.BuildCosts"/>.</summary>
    public static string? Check(decimal? price, ComparablePrice? comparable)
    {
        if (price is not { } p || p <= 0) return null;
        if (p < 10) return $"Preço anunciado de R$ {p:N2} parece simbólico ou fictício; confirme o valor real com o vendedor.";
        var digits = decimal.Truncate(p).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (digits.Length >= 5 && (digits.Distinct().Count() == 1 || IsRun(digits)))
            return $"Preço anunciado de R$ {p:N0} parece uma sequência de dígitos (valor fictício); confirme o valor real com o vendedor.";
        if (comparable is { Count: >= 2, Median: > 0 } c)
        {
            var ratio = p / c.Median;
            if (ratio < 0.3m) return $"Preço anunciado muito abaixo da mediana de R$ {c.Median:N2} (menos de 30%): pode ser fictício, golpe ou erro; confirme.";
            if (ratio > 3m) return $"Preço anunciado mais de 3 vezes a mediana de R$ {c.Median:N2}: pode ser erro ou valor fictício; confirme.";
        }
        return null;
    }

    /// <summary>Sequência consecutiva crescente ou decrescente (12345, 987654).</summary>
    static bool IsRun(string d)
    {
        bool up = true, down = true;
        for (int i = 1; i < d.Length; i++)
        {
            up &= d[i] == d[i - 1] + 1;
            down &= d[i] == d[i - 1] - 1;
        }
        return up || down;
    }
}
