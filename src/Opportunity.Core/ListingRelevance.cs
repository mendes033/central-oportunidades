using System.Text.RegularExpressions;

namespace Opportunity.Core;

public enum Relevance { Relevant, Uncertain, Irrelevant }

/// <param name="Reason">Motivo em pt-BR, exibido ao usuário.</param>
public sealed record RelevanceVerdict(Relevance Kind, string Reason)
{
    public static RelevanceVerdict Ok(string reason) => new(Relevance.Relevant, reason);
    public static RelevanceVerdict Unsure(string reason) => new(Relevance.Uncertain, reason);
    public static RelevanceVerdict Out(string reason) => new(Relevance.Irrelevant, reason);
}

/// <summary>
/// Famílias genéricas de produto. O perfil define a(s) família(s) desejada(s) (nome e palavras-chave); um anúncio só é
/// considerado de outro tipo quando o TÍTULO cita explicitamente famílias e nenhuma delas é a desejada.
/// Citar outro item (troca por console, monitor incluso) não exclui: basta o título citar a família desejada.
/// Especificações típicas da família desejada no título (ex.: processador/placa de vídeo para computador) tornam o caso incerto, nunca excluído.
/// </summary>
public static class ProductFamilies
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    sealed record Family(string Id, string Label, Regex Terms, Regex? Specs);

    static readonly Family[] All =
    [
        new("computer", "computador", new(@"\b(?:pc|pcs|computador(?:es)?|desktop|desktops|notebook|notebooks|laptop|laptops|macbook|imac|mini ?pc|all ?in ?one|setup (?:completo|gamer)|workstation)\b", Opt),
            new(@"\b(?:ryzen|core ?i[3579]|i[3579][ -]?\d{3,5}[a-z]{0,2}|xeon|pentium|celeron|athlon|threadripper|rtx|gtx|geforce|radeon|rx ?\d{3,4}|ddr[345]|nvme|placa[ -]mae|placa de video|processador|gabinete|water ?cooler|fonte (?:\d{3,4} ?w|real|atx))\b", Opt)),
        new("console", "console de videogame", new(@"\b(?:ps ?[1-5]|playstation|xbox|nintendo|switch (?:oled|lite)|consoles?|video ?games?|game ?boy|steam deck|mega drive|atari|wii)\b", Opt), null),
        new("monitor", "monitor", new(@"\bmonitor(?:es)?\b", Opt), null),
        new("tv", "televisão", new(@"\b(?:tvs?|televisao|televisor|smart ?tv)\b", Opt), null),
        new("phone", "celular", new(@"\b(?:iphone|celular(?:es)?|smartphone|galaxy [a-z]\d{1,2}|redmi|xiaomi|poco [a-z]\d|moto [ge]\d*)\b", Opt), null),
        new("tablet", "tablet", new(@"\b(?:ipad|tablets?)\b", Opt), null),
        new("peripheral", "periférico", new(@"\b(?:teclado|mouse|headset|webcam|mousepad|joystick)\b", Opt), null),
        new("vehicle", "veículo", new(@"\b(?:carros?|motocicleta|automovel|caminhonete|bicicleta|bike|scooter)\b", Opt), null),
        new("furniture", "móvel ou eletrodoméstico", new(@"\b(?:geladeira|fogao|microondas|maquina de lavar|sofa|guarda[- ]roupa|colchao|ventilador|ar condicionado|mesa|cadeira|armario|estante)\b", Opt), null),
        new("camera", "câmera", new(@"\b(?:cameras?|gopro|drone|lente)\b", Opt), null),
        new("audio", "áudio", new(@"\b(?:caixa de som|soundbar|fone de ouvido|airpods|amplificador)\b", Opt), null),
    ];

    public static HashSet<string> Detect(string? text)
    {
        var f = PageExtraction.Fold(text);
        return All.Where(x => x.Terms.IsMatch(f)).Select(x => x.Id).ToHashSet();
    }

    public static string LabelOf(string id) => All.First(x => x.Id == id).Label;

    /// <summary>O título cita especificações típicas de alguma das famílias desejadas?</summary>
    public static bool MatchesSpecs(IEnumerable<string> familyIds, string? title)
    {
        var f = PageExtraction.Fold(title);
        return All.Where(x => x.Specs is not null && familyIds.Contains(x.Id)).Any(x => x.Specs!.IsMatch(f));
    }
}

public static class ListingRelevance
{
    /// <summary>
    /// Tipo de item. Sem família reconhecida no perfil ou no título: incerto (nunca falso "relevante" nem exclusão).
    /// Preço, condição, requisitos e atributos opcionais NÃO entram: item barato ou que precisa de melhorias continua relevante.
    /// </summary>
    public static RelevanceVerdict AssessCategory(string profileName, IEnumerable<string> keywords, string? profileDescription, string? listingTitle)
    {
        var desired = ProductFamilies.Detect(profileName + " " + string.Join(' ', keywords));
        if (desired.Count == 0) desired = ProductFamilies.Detect(profileDescription);
        if (desired.Count == 0) return RelevanceVerdict.Unsure("Tipo de item do perfil não reconhecido; não foi possível conferir o tipo do anúncio.");
        var found = ProductFamilies.Detect(listingTitle);
        if (found.Count == 0) return RelevanceVerdict.Unsure("O título não deixa claro o tipo de item; confirme no anúncio.");
        if (found.Overlaps(desired))
            return found.Count == 1 ? RelevanceVerdict.Ok("O título indica o tipo de item procurado.")
                : RelevanceVerdict.Unsure("O título cita o tipo procurado e outros itens (troca, brinde ou acessório); confirme no anúncio.");
        if (ProductFamilies.MatchesSpecs(desired, listingTitle))
            return RelevanceVerdict.Unsure("O título cita componentes do tipo procurado e outro item; confirme no anúncio.");
        var label = string.Join(", ", found.Select(ProductFamilies.LabelOf).OrderBy(x => x, StringComparer.Ordinal));
        return RelevanceVerdict.Out($"O título indica outro tipo de item ({label}), não o do perfil ({string.Join(", ", desired.Select(ProductFamilies.LabelOf).OrderBy(x => x, StringComparer.Ordinal))}).");
    }

    /// <summary>
    /// Região. <paramref name="geocodedKm"/> é a menor distância entre a origem e as interpretações geocodificadas do local;
    /// <paramref name="uf"/> é o estado (do texto do local ou do subdomínio da OLX). Local desconhecido = incerto.
    /// Só exclui se estiver MUITO fora do raio (mais de 1,5x o raio e pelo menos 100 km além dele).
    /// A distância mínima até a caixa do estado é só um limite inferior: nunca prova que o anúncio está dentro do raio. Se a geocodificação
    /// diz que o local está MAIS PERTO do que a caixa do estado permite (geocodificação e estado se contradizem: homônimo, estado errado
    /// no texto), o resultado é incerto, nunca oculto.
    /// </summary>
    public static RelevanceVerdict AssessRegion(GeoPoint? origin, double? radiusKm, double? geocodedKm, string? uf)
    {
        if (origin is null || !origin.IsValid || radiusKm is not > 0)
            return RelevanceVerdict.Unsure("Perfil sem origem ou raio: região não conferida.");
        double? boxKm = uf is not null ? Regions.DistanceToStateKm(origin, uf) : null;
        // O ponto geocodificado deveria estar dentro do estado: nunca pode ficar mais perto da origem que a caixa do estado (folga de 5 km).
        if (geocodedKm is { } gk && boxKm is { } bk && gk + 5 < bk)
            return RelevanceVerdict.Unsure($"O local geocodificado ({gk:0} km) e o estado {uf} (a pelo menos {bk:0} km) se contradizem; região não confirmada.");
        double? km = geocodedKm ?? boxKm;
        if (km is null) return RelevanceVerdict.Unsure("Localização desconhecida; não confirmada dentro do raio.");
        var radius = radiusKm.Value;
        var far = Math.Max(radius * 1.5, radius + 100);
        string basis = geocodedKm is not null ? "local do anúncio" : $"estado {uf} (distância mínima até o estado)";
        if (km > far) return RelevanceVerdict.Out($"{char.ToUpperInvariant(basis[0])}{basis[1..]} fica a pelo menos {km:0} km da origem; o raio do perfil é {radius:0} km.");
        // Só o estado é conhecido: ele quase sempre é maior que o raio, então nunca confirma que o anúncio está dentro dele.
        if (geocodedKm is null) return RelevanceVerdict.Unsure($"Só o estado ({uf}) é conhecido; o local exato não foi confirmado dentro do raio.");
        if (km <= radius) return RelevanceVerdict.Ok($"Dentro do raio ({km:0} km, aproximado) segundo o {basis}; confirme no anúncio.");
        return RelevanceVerdict.Unsure($"Possivelmente fora do raio ({km:0} km, aproximado) segundo o {basis}.");
    }

    /// <summary>Exclui se qualquer critério exclui; senão incerto se algum for incerto; senão relevante.</summary>
    public static RelevanceVerdict Combine(RelevanceVerdict category, RelevanceVerdict region)
    {
        if (category.Kind == Relevance.Irrelevant) return category;
        if (region.Kind == Relevance.Irrelevant) return region;
        if (category.Kind == Relevance.Uncertain) return category;
        if (region.Kind == Relevance.Uncertain) return region;
        return RelevanceVerdict.Ok(category.Reason + " " + region.Reason);
    }
}

/// <summary>Estados do Brasil por caixa delimitadora generosa (arredondada para fora): a distância mínima à caixa subestima a real, nunca superestima.</summary>
public static class Regions
{
    sealed record Box(double MinLat, double MaxLat, double MinLon, double MaxLon);

    static readonly Dictionary<string, Box> Boxes = new()
    {
        ["AC"] = new(-11.2, -7.0, -74.1, -66.5), ["AL"] = new(-10.6, -8.7, -38.3, -35.1), ["AP"] = new(-1.3, 4.5, -54.9, -49.8),
        ["AM"] = new(-9.9, 2.3, -73.9, -56.0), ["BA"] = new(-18.4, -8.5, -46.7, -37.3), ["CE"] = new(-7.9, -2.7, -41.5, -37.2),
        ["DF"] = new(-16.1, -15.4, -48.3, -47.2), ["ES"] = new(-21.4, -17.8, -41.9, -39.6), ["GO"] = new(-19.6, -12.3, -53.3, -45.8),
        ["MA"] = new(-10.3, -1.0, -48.8, -41.7), ["MT"] = new(-18.1, -7.3, -61.7, -50.1), ["MS"] = new(-24.1, -17.1, -58.2, -50.9),
        ["MG"] = new(-22.95, -14.2, -51.1, -39.8), ["PA"] = new(-9.9, 2.7, -58.9, -46.0), ["PB"] = new(-8.4, -6.0, -38.8, -34.7),
        ["PR"] = new(-26.8, -22.5, -54.7, -48.0), ["PE"] = new(-9.6, -7.2, -41.4, -32.3), ["PI"] = new(-10.95, -2.7, -45.1, -40.3),
        ["RJ"] = new(-23.4, -20.7, -44.9, -40.9), ["RN"] = new(-6.99, -4.8, -38.7, -34.9), ["RS"] = new(-33.8, -27.0, -57.7, -49.6),
        ["RO"] = new(-13.7, -8.7, -66.9, -59.7), ["RR"] = new(-1.6, 5.3, -64.9, -58.8), ["SC"] = new(-29.4, -25.9, -53.9, -48.3),
        ["SP"] = new(-25.4, -19.7, -53.2, -44.1), ["SE"] = new(-11.6, -9.5, -38.3, -36.3), ["TO"] = new(-13.5, -5.1, -50.8, -45.6),
    };

    static readonly Dictionary<string, string> Names = new()
    {
        ["acre"] = "AC", ["alagoas"] = "AL", ["amapa"] = "AP", ["amazonas"] = "AM", ["bahia"] = "BA", ["ceara"] = "CE",
        ["distrito federal"] = "DF", ["espirito santo"] = "ES", ["goias"] = "GO", ["maranhao"] = "MA", ["mato grosso"] = "MT",
        ["mato grosso do sul"] = "MS", ["minas gerais"] = "MG", ["para"] = "PA", ["paraiba"] = "PB", ["parana"] = "PR",
        ["pernambuco"] = "PE", ["piaui"] = "PI", ["rio de janeiro"] = "RJ", ["rio grande do norte"] = "RN", ["rio grande do sul"] = "RS",
        ["rondonia"] = "RO", ["roraima"] = "RR", ["santa catarina"] = "SC", ["sao paulo"] = "SP", ["sergipe"] = "SE", ["tocantins"] = "TO",
    };

    static readonly Regex OlxHost = new(@"^([a-z]{2})\.olx\.com\.br$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsUf(string? s) => s is not null && s.Length == 2 && Boxes.ContainsKey(s.ToUpperInvariant());

    /// <summary>Estado no fim do texto do local: "Altinópolis, SP", "Ribeirão Preto - SP", "Rio Branco, Acre". Um único termo não conta.</summary>
    public static string? UfFromText(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        var tokens = location.Split([',', '-', '/', '–', '(', ')'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2) return null;
        var last = tokens[^1];
        if (last.Length == 2 && last.All(char.IsUpper) && IsUf(last)) return last;
        return Names.TryGetValue(PageExtraction.Fold(last).Trim(), out var uf) ? uf : null;
    }

    /// <summary>A OLX usa o estado como subdomínio (ac.olx.com.br): informação objetiva da própria URL.</summary>
    public static string? UfFromOlxUrl(string? url)
    {
        if (!SafeUrl.TryHttp(url, out var u)) return null;
        var m = OlxHost.Match(u.Host);
        return m.Success && IsUf(m.Groups[1].Value) ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>Distância mínima (km) da origem à caixa do estado; 0 se a origem está dentro dela.</summary>
    public static double? DistanceToStateKm(GeoPoint origin, string uf)
    {
        if (!Boxes.TryGetValue(uf.ToUpperInvariant(), out var b)) return null;
        var nearest = new GeoPoint(Math.Clamp(origin.Lat, b.MinLat, b.MaxLat), Math.Clamp(origin.Lon, b.MinLon, b.MaxLon));
        return Travel.HaversineKm(origin, nearest);
    }
}
