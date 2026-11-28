using System.Text.Json;
using System.Text.Json.Serialization;
using Opportunity.Core;

namespace Opportunity.Infrastructure;

public static class Json
{
    public static readonly JsonSerializerOptions Options = Create();

    static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PropertyNameCaseInsensitive = true,
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
        return o;
    }

    public static string Ser<T>(T v) => JsonSerializer.Serialize(v, Options);
    public static T? De<T>(string? s) => string.IsNullOrWhiteSpace(s) ? default : JsonSerializer.Deserialize<T>(s, Options);
}

public sealed record OriginDto(string Label, double Lat, double Lon);

public sealed record ProfileParamsDto
{
    public List<string> Keywords { get; init; } = [];
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public string? Location { get; init; }
    public double? RadiusKm { get; init; }
    public List<string> MustHave { get; init; } = [];
    public List<string> NiceToHave { get; init; } = [];
    public string Condition { get; init; } = "any";
}

public sealed record AiSelectionDto(string Provider, string? Model);

public sealed record SourceStatusDto(string Source, string Status, string Message);

public sealed record RunDto(long Id, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? Summary,
    List<SourceStatusDto> SourceStatus, bool AlreadyActive = false);

/// <summary>Irrelevant: resultados indexados que a Central ocultou da visão principal por serem claramente de outro tipo/região (não entram nos demais totais).</summary>
public sealed record ProfileCountsDto(int Total, int New, int Favorite, int Discarded, int Purchased, int Irrelevant = 0);

public sealed record ProfileDto
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public ProfileParamsDto Params { get; init; } = new();
    public decimal? BudgetTotal { get; init; }
    public List<string> Sources { get; init; } = ["manual"];
    public int FrequencyMinutes { get; init; } = 360;
    public bool Paused { get; init; }
    public AiSelectionDto Ai { get; init; } = new("inherit", null);
    public OriginDto? Origin { get; init; }
    public DateTimeOffset? LastRunAt { get; init; }
    public DateTimeOffset? NextRunAt { get; init; }
    public RunDto? LastRun { get; init; }
    public ProfileCountsDto Counts { get; init; } = new(0, 0, 0, 0, 0);
}

public sealed record PricePointDto(DateTimeOffset At, decimal Price);

public sealed record TravelDto(decimal? Value, CostKind Kind, double? DistanceKm, double? DurationMin,
    TravelMethod Method, bool TollsKnown, string? Note);

public sealed record CostsDto(Money Listing, UpgradeCosts Upgrades, TravelDto Travel, TotalCost Total, BudgetStatus? Budget);

public sealed record AnalysisDto
{
    public long Id { get; init; }
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string Provider { get; init; } = "none";
    public string? Model { get; init; }
    public double? Score { get; init; }
    public string Confidence { get; init; } = "low";
    public int? Rank { get; init; }
    public string Summary { get; init; } = "";
    public List<Requirement> Requirements { get; init; } = [];
    public CostsDto Costs { get; init; } = default!;
    public List<ReferencePrice> References { get; init; } = [];
    public ComparablePrice? ComparablePrice { get; init; }
    public decimal? SuggestedMaxPrice { get; init; }
    public List<string> Uncertainties { get; init; } = [];
    /// <summary>Motivo (pt-BR) quando o preço anunciado parece simbólico/fictício/fora da realidade (<see cref="PriceSanity"/>); é suspeita, nunca certeza. Null = sem suspeita (ou análise antiga).</summary>
    public string? PriceSuspicion { get; init; }
    public List<ScoreComponent> Components { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
}

public sealed record ListingDto
{
    public long Id { get; init; }
    public long ProfileId { get; init; }
    public string Source { get; init; } = "";
    public string SourceId { get; init; } = "";
    public string? Url { get; init; }
    public string Title { get; init; } = "";
    public decimal? Price { get; init; }
    public string Currency { get; init; } = "BRL";
    public string? Location { get; init; }
    public string? Description { get; init; }
    public List<string> ImageUrls { get; init; } = [];
    public DateTimeOffset CollectedAt { get; init; }
    public DateTimeOffset FirstSeenAt { get; init; }
    public DateTimeOffset LastSeenAt { get; init; }
    public string State { get; init; } = "new";
    /// <summary>Resultado de busca indexada (não importado manualmente): preço, local e descrição vêm da web e devem ser confirmados no anúncio.</summary>
    public bool Indexed { get; init; }
    /// <summary>Quando preenchido, a Central ocultou este resultado da visão principal por ser claramente irrelevante (o motivo fica aqui).</summary>
    public string? IrrelevantReason { get; init; }
    public List<PricePointDto> PriceHistory { get; init; } = [];
    /// <summary>Análise ATUAL: sempre da versão mais recente do anúncio. Nunca uma análise de versão anterior.</summary>
    public AnalysisDto? Analysis { get; init; }
    /// <summary>Existe análise, mas de uma versão anterior do anúncio (dados mudaram depois): ela não é exibida nem ranqueada até a reanálise.</summary>
    public bool AnalysisOutdated { get; init; }
    /// <summary>Versão mais recente do anúncio (uso interno; não vai para a API).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long VersionId { get; init; }
}

public sealed record ImportRequest(string? Url, string Title, decimal? Price, string? Location, string? Description, string? Source);

public sealed record SettingsDto
{
    public AiSelectionDto Ai { get; init; } = new("none", null);
    public TravelSettingsDto Travel { get; init; } = new();
    public SearchSettingsDto Search { get; init; } = new();
    public Dictionary<string, bool> Secrets { get; init; } = new() { ["openai"] = false, ["anthropic"] = false, ["search"] = false };
    public bool SchedulerEnabled { get; init; } = true;
}

public sealed record TravelSettingsDto
{
    public OriginDto? Origin { get; init; }
    public decimal ConsumptionKmPerL { get; init; } = 12;
    public decimal FuelPricePerL { get; init; } = 6;
    public bool RoundTrip { get; init; } = true;
}

public sealed record SearchSettingsDto { public string Provider { get; init; } = "none"; }
