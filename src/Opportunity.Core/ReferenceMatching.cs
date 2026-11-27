using System.Text.RegularExpressions;

namespace Opportunity.Core;

/// <summary>
/// Comparação conservadora entre anúncios/referências: exige condição explícita igual, o MESMO conjunto de códigos de modelo
/// específicos (ex.: 27gp850, rtx4070; capacidades como 16gb/144hz não contam) e as mesmas marcas de variante
/// (ti, super, pro...), de defeito/peças e de acessório. Títulos sem código de modelo nunca casam.
/// </summary>
public static partial class ReferenceMatching
{
    public static bool MatchesUpgrade(string requested, string title)
    {
        var wanted = Normalize(requested);
        var found = Normalize(title);
        var ids = SpecificModel().Matches(wanted).Select(m => m.Value).ToArray();
        if (ids.Length == 0 || ids.Any(id => !SpecificModel().Matches(found).Any(m => m.Value == id)))
            return false;
        foreach (var variant in new[] { "ti", "super", "mobile", "notebook", "laptop" })
        {
            var pattern = $@"\b{variant}\b";
            if (Regex.IsMatch(wanted, pattern) != Regex.IsMatch(found, pattern)) return false;
        }
        return true;
    }

    public static bool Matches(string title, ItemCondition condition, string otherTitle, ItemCondition otherCondition)
    {
        if (condition == ItemCondition.Unknown || condition != otherCondition)
        {
            return false;
        }

        var left = Normalize(title);
        var right = Normalize(otherTitle);
        var models = ModelCodes(left);
        return models.Count > 0 && models.SetEquals(ModelCodes(right)) && Marks(left) == Marks(right);
    }

    /// <summary>Códigos de modelo: letras+dígitos, 4+ caracteres, 3+ dígitos, que não sejam capacidade/unidade (16gb, 144hz, 1080p).</summary>
    static HashSet<string> ModelCodes(string normalized) =>
        SpecificModel().Matches(normalized).Select(m => m.Value)
            .Where(v => v.Count(char.IsDigit) >= 3 && !SpecUnit().IsMatch(v))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Marcas que mudam o preço: variante do modelo, defeito/peças, acessório. Presença precisa ser igual nos dois títulos.</summary>
    static string Marks(string normalized)
    {
        var text = NoDefect().Replace(normalized, " ");
        var marks = Variant().Matches(text).Select(m => "v:" + m.Value)
            .Concat(Defect().Matches(text).Select(_ => "d"))
            .Concat(Accessory().Matches(text).Select(_ => "a"))
            .Distinct().OrderBy(x => x, StringComparer.Ordinal);
        return string.Join('|', marks);
    }

    private static string Normalize(string value) => ModelPrefix().Replace(Space().Replace(value.Trim().ToLowerInvariant(), " "), "$1$2");

    [GeneratedRegex("\\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"\b(rtx|gtx|rx)\s+(\d{3,5})\b")]
    private static partial Regex ModelPrefix();

    [GeneratedRegex(@"\b(?=[a-z0-9-]{4,}\b)(?=[a-z0-9-]*[a-z])(?=[a-z0-9-]*[0-9])[a-z0-9-]+\b")]
    private static partial Regex SpecificModel();

    [GeneratedRegex(@"^\d+(gb|tb|mb|hz|khz|mhz|ghz|w|wh|mah|mp|pol|cm|mm|kg|ml|v|k|p)$")]
    private static partial Regex SpecUnit();

    [GeneratedRegex(@"\b(ti|super|mobile|pro|max|mini|plus|lite|slim|oled|xt|xtx|ultra)\b")]
    private static partial Regex Variant();

    [GeneratedRegex(@"\bsem\s+defeitos?\b")]
    private static partial Regex NoDefect();

    [GeneratedRegex(@"\b(defeito|defeitos|defeituos[oa]|quebrad[oa]|trincad[oa]|sucata|pe[cç]as|conserto|bloquead[oa]|icloud|travad[oa]|avariad[oa])\b")]
    private static partial Regex Defect();

    [GeneratedRegex(@"\b(capa|case|suporte|cabo|carregador|pel[ií]cula|bateria|adaptador)\b")]
    private static partial Regex Accessory();
}
