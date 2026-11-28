namespace Opportunity.Core;

public enum CostKind { Known, Estimated, Unknown }

public enum Confidence { Low, Medium, High }

public enum RequirementStatus { Met, Unmet, Unknown }

public enum TravelMethod { Route, StraightLine, Unknown }

public enum ItemCondition { Unknown, New, Used }

/// <summary>Valor monetário. Value == null significa desconhecido (nunca zero).</summary>
public sealed record Money(decimal? Value, CostKind Kind)
{
    public static Money Unknown { get; } = new(null, CostKind.Unknown);
    public static Money Known(decimal v) => new(Math.Round(v, 2), CostKind.Known);
    public static Money Estimated(decimal v) => new(Math.Round(v, 2), CostKind.Estimated);
}

public sealed record Requirement(string Text, RequirementStatus Status, string? Note);

public sealed record UpgradeEstimate(string Name, decimal? Value, CostKind Kind, string? Note);

public sealed record ReferencePrice(
    string Title, string Url, decimal Price, ItemCondition Condition,
    DateTimeOffset RetrievedAt, string Source, string? Attributes);

public sealed record TravelCost(
    Money Cost, double? DistanceKm, double? DurationMin, TravelMethod Method, bool TollsKnown, string? Note);

public sealed record UpgradeCosts(decimal? Value, CostKind Kind, IReadOnlyList<UpgradeEstimate> Items);

public sealed record TotalCost(decimal? Value, CostKind Kind, IReadOnlyList<string> UnknownParts);

public sealed record BudgetStatus(decimal Limit, decimal? Remaining, decimal Excess);

public sealed record CostBreakdown(
    Money Listing, UpgradeCosts Upgrades, TravelCost Travel, TotalCost Total, BudgetStatus? Budget);

public sealed record ComparablePrice(decimal Median, int Count, double DeltaPct);

public sealed record ScoreComponent(string Key, string Label, double Points, double Max, string Note, bool HasData);

public sealed record RankingInput(
    decimal? ListingPrice,
    decimal? BudgetTotal,
    ItemCondition ProfileCondition,
    IReadOnlyList<Requirement> Requirements,
    IReadOnlyList<UpgradeEstimate> Upgrades,
    TravelCost Travel,
    IReadOnlyList<ReferencePrice> References,
    IReadOnlyList<string> Uncertainties,
    // ListingPriceUnconfirmed: preço vindo de busca indexada (não digitado por quem importou) é estimativa até ser confirmado no anúncio.
    bool ListingPriceUnconfirmed = false);

public sealed record RankingResult(
    double? Score,
    Confidence Confidence,
    CostBreakdown Costs,
    ComparablePrice? Comparable,
    IReadOnlyList<ScoreComponent> Components,
    IReadOnlyList<string> Uncertainties,
    IReadOnlyList<string> Warnings);
