namespace Opportunity.Core;

public sealed record GeoPoint(double Lat, double Lon)
{
    public bool IsValid => Lat is >= -90 and <= 90 && Lon is >= -180 and <= 180;
}

public static class Travel
{
    /// <summary>Limites de plausibilidade (km/L e R$/L): valores acima são tratados como inválidos e evitam estouro numérico.</summary>
    public const decimal MaxConsumptionKmPerL = 1000m, MaxFuelPricePerL = 1000m;

    public static double HaversineKm(GeoPoint a, GeoPoint b)
    {
        const double R = 6371.0088;
        double dLat = ToRad(b.Lat - a.Lat), dLon = ToRad(b.Lon - a.Lon);
        double h = Math.Pow(Math.Sin(dLat / 2), 2) +
                   Math.Cos(ToRad(a.Lat)) * Math.Cos(ToRad(b.Lat)) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    static double ToRad(double d) => d * Math.PI / 180.0;

    public static TravelCost Unknown(string note) => new(Money.Unknown, null, null, TravelMethod.Unknown, false, note);

    /// <summary>
    /// Custo de combustível. distanceKm é de ida; roundTrip dobra. Pedágios nunca são considerados conhecidos
    /// (nenhuma fonte gratuita validada fornece pedágios no Brasil).
    /// </summary>
    public static TravelCost Cost(double? distanceKm, double? durationMin, TravelMethod method,
        decimal? consumptionKmPerL, decimal? fuelPricePerL, bool roundTrip)
    {
        if (distanceKm is null || distanceKm < 0 || !double.IsFinite(distanceKm.Value) || distanceKm > 1_000_000)
            return Unknown("Distância indisponível (origem ou destino ausente/ambíguo).");
        if (consumptionKmPerL is null || consumptionKmPerL <= 0 || consumptionKmPerL > MaxConsumptionKmPerL)
            return new(Money.Unknown, distanceKm, durationMin, method, false, "Consumo inválido ou ausente (deve ser maior que zero e plausível).");
        if (fuelPricePerL is null || fuelPricePerL < 0 || fuelPricePerL > MaxFuelPricePerL)
            return new(Money.Unknown, distanceKm, durationMin, method, false, "Preço do combustível inválido ou ausente.");

        decimal km = (decimal)distanceKm.Value * (roundTrip ? 2m : 1m);
        decimal cost = km / consumptionKmPerL.Value * fuelPricePerL.Value;
        string? note = method switch
        {
            TravelMethod.StraightLine => "Distância em linha reta: aproximação que pode subestimar a viagem. Pedágios desconhecidos.",
            TravelMethod.Route => "Rota por estrada; pedágios desconhecidos.",
            _ => null,
        };
        note = (note ?? "") + (roundTrip ? " Combustível estimado para ida e volta." : " Combustível estimado somente para ida.");
        // Mesmo por rota o custo é estimativa (consumo real, trânsito e pedágios variam): nunca "conhecido".
        return new(new Money(Math.Round(cost, 2), CostKind.Estimated), Math.Round(distanceKm.Value, 1),
            durationMin is null ? null : Math.Round(durationMin.Value, 0), method, false, note);
    }
}
